using System.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Data.SqlClient;
using System.Diagnostics;

namespace ProyectoETL.Data.Cargas;

public class HechosLoader
{
    private readonly string _cadenaConexion;
    private readonly StagingReader _lector;
    private readonly ClasificadorOpiniones _clasificador;
    private readonly ILogger<HechosLoader> _logger;

    public HechosLoader(string cadenaConexion, StagingReader lector,
        ClasificadorOpiniones clasificador, ILogger<HechosLoader> logger)
    {
        _cadenaConexion = cadenaConexion;
        _lector = lector;
        _clasificador = clasificador;
        _logger = logger;
    }

    // Lee el staging y devuelve reseñas y comentarios ya clasificados.
    public (DataTable Resenas, DataTable Comentarios) PrepararTablas()
    {
        var carpeta = _lector.BuscarUltimaCarpeta();

        var clasificaciones = _lector.LeerTabla(carpeta, "BaseDeDatos_Clasificaciones.json",
            ("IdClasificacion", typeof(int)), ("NombreClasificacion", typeof(string)));
        var ids = ClasificadorOpiniones.ObtenerIds(clasificaciones);

        var resenas = _lector.LeerTabla(carpeta, "BaseDeDatos_ResenasWeb.json",
            ("IdReview", typeof(int)), ("IdCliente", typeof(int)), ("IdProducto", typeof(int)),
            ("Fecha", typeof(DateTime)), ("IdClasificacion", typeof(int)),
            ("Comentario", typeof(string)), ("Rating", typeof(int)));
        _clasificador.Aplicar(resenas, ids);
        Resumir("Reseñas web", resenas, ids);

        var comentarios = _lector.LeerTabla(carpeta, "API_ComentariosRedes.json",
            ("IdComentario", typeof(int)), ("IdCliente", typeof(int)), ("IdProducto", typeof(int)),
            ("IdFuente", typeof(int)), ("Fecha", typeof(DateTime)),
            ("IdClasificacion", typeof(int)), ("Comentario", typeof(string)));
        _clasificador.Aplicar(comentarios, ids);
        Resumir("Comentarios de redes", comentarios, ids);

        return (resenas, comentarios);
    }

    // Carga las dos tablas de hechos en una sola transacción.
    public async Task<List<string>> CargarAsync(CancellationToken ct)
    {
        var (resenas, comentarios) = PrepararTablas();
        var mensajes = new List<string>();

        await using var cn = new SqlConnection(_cadenaConexion);
        await cn.OpenAsync(ct);
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(ct);

        try
        {
            mensajes.Add(await EjecutarAsync(cn, tx, "Carga.usp_CargarFactWebReviews",
                "@p_reviews", "Carga.TT_WebReview", resenas, ct));
            mensajes.Add(await EjecutarAsync(cn, tx, "Carga.usp_CargarFactSocialComments",
                "@p_comentarios", "Carga.TT_SocialComment", comentarios, ct));

            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }

        return mensajes;
    }

    // Llama a un procedimiento enviando la tabla como parámetro tipo tabla (TVP).
    private async Task<string> EjecutarAsync(SqlConnection cn, SqlTransaction tx, string procedimiento,
        string parametro, string tipoDeTabla, DataTable tabla, CancellationToken ct)
    {
        var reloj = Stopwatch.StartNew();

        await using var cmd = new SqlCommand(procedimiento, cn, tx)
        {
            CommandType = CommandType.StoredProcedure
        };
        cmd.Parameters.Add(new SqlParameter(parametro, SqlDbType.Structured)
        {
            TypeName = tipoDeTabla,
            Value = tabla
        });
        var resultado = new SqlParameter("@p_result", SqlDbType.VarChar, -1)
        {
            Direction = ParameterDirection.Output
        };
        cmd.Parameters.Add(resultado);

        await cmd.ExecuteNonQueryAsync(ct);

        var mensaje = (string)resultado.Value;
        _logger.LogInformation("{Procedimiento}: {Filas} filas enviadas. {Mensaje} ({Ms} ms)",
            procedimiento, tabla.Rows.Count, mensaje, reloj.ElapsedMilliseconds);
        return mensaje;
    }

    // Registra cuántas opiniones quedaron en cada clasificación.
    private void Resumir(string nombre, DataTable tabla, Dictionary<string, int> ids)
    {
        var nombres = ids.ToDictionary(p => p.Value, p => p.Key);
        var resumen = tabla.AsEnumerable()
            .GroupBy(f => nombres[(int)f["IdClasificacion"]])
            .Select(g => $"{g.Key}: {g.Count()}");
        _logger.LogInformation("{Tabla}: {Filas} filas clasificadas. {Resumen}",
            nombre, tabla.Rows.Count, string.Join(", ", resumen));
    }
}