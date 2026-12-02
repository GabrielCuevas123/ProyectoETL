using System.Data;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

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

    // Lee el staging y devuelve reseñas, comentarios y encuestas listos para cargar.
    public (DataTable Resenas, DataTable Comentarios, DataTable Encuestas) PrepararTablas()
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

        var encuestas = PrepararEncuestas(carpeta, ids);
        Resumir("Encuestas", encuestas, ids);

        return (resenas, comentarios, encuestas);
    }

    // Las encuestas ya traen su clasificación; solo se convierte a id.
    // Todas reciben la primera fuente de tipo "CSV", igual que en el ETL de la consola.
    private DataTable PrepararEncuestas(string carpeta, Dictionary<string, int> ids)
    {
        var fuentes = _lector.LeerTabla(carpeta, "BaseDeDatos_Fuentes.json",
            ("IdFuente", typeof(int)), ("NombreFuente", typeof(string)));
        var idFuenteCsv = fuentes.AsEnumerable()
            .Where(f => string.Equals((string)f["NombreFuente"], "CSV", StringComparison.OrdinalIgnoreCase))
            .Select(f => (int)f["IdFuente"])
            .DefaultIfEmpty(0)
            .Min();
        if (idFuenteCsv == 0)
            throw new InvalidOperationException("No hay ninguna fuente de tipo 'CSV' en el staging.");

        // En el JSON todos los valores de las encuestas vienen como texto.
        var crudo = _lector.LeerTabla(carpeta, "CSV_Encuestas.json",
            ("IdOpinion", typeof(string)), ("IdCliente", typeof(string)), ("IdProducto", typeof(string)),
            ("Fecha", typeof(string)), ("Comentario", typeof(string)),
            ("Clasificacion", typeof(string)), ("PuntajeSatisfaccion", typeof(string)));

        var encuestas = new DataTable();
        encuestas.Columns.Add("IdSurvey", typeof(int));
        encuestas.Columns.Add("IdCliente", typeof(int));
        encuestas.Columns.Add("IdProducto", typeof(int));
        encuestas.Columns.Add("IdFuente", typeof(int));
        encuestas.Columns.Add("IdClasificacion", typeof(int));
        encuestas.Columns.Add("Fecha", typeof(DateTime));
        encuestas.Columns.Add("Comentario", typeof(string));
        encuestas.Columns.Add("PuntajeClasificacion", typeof(int));

        foreach (DataRow f in crudo.Rows)
        {
            var nombre = (string)f["Clasificacion"];
            var idClasificacion = ids.First(p => string.Equals(p.Key, nombre, StringComparison.OrdinalIgnoreCase)).Value;

            encuestas.Rows.Add(
                int.Parse((string)f["IdOpinion"], CultureInfo.InvariantCulture),
                int.Parse((string)f["IdCliente"], CultureInfo.InvariantCulture),
                int.Parse((string)f["IdProducto"], CultureInfo.InvariantCulture),
                idFuenteCsv,
                idClasificacion,
                DateTime.Parse((string)f["Fecha"], CultureInfo.InvariantCulture),
                (string)f["Comentario"],
                int.Parse((string)f["PuntajeSatisfaccion"], CultureInfo.InvariantCulture));
        }

        return encuestas;
    }

    // Carga los tres hechos en una sola transacción.
    public async Task<List<string>> CargarAsync(CancellationToken ct)
    {
        var (resenas, comentarios, encuestas) = PrepararTablas();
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
            mensajes.Add(await EjecutarAsync(cn, tx, "Carga.usp_CargarFactSurveys",
                "@p_surveys", "Carga.TT_Survey", encuestas, ct));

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