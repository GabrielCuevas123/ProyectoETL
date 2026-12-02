using System.Globalization;
using System.Text;
using System.Data;

namespace ProyectoETL.Data.Cargas;

public class ClasificadorOpiniones
{
    // Se revisan en este orden: negativas, neutras y positivas.
    private static readonly string[] Negativas =
    {
        "mala calidad", "pesima", "danado", "decepcion", "insatisfecho",
        "no cumple", "no funciona", "dejo de funcionar", "lento", "tardio",
        "no lo recomiendo", "se rompio", "no volveria", "no resolvio"
    };

    private static readonly string[] Neutras =
    {
        "ni malo ni", "nada excepcional", "nada especial", "sin mayor novedad",
        "sin comentarios", "lo basico", "cumple su funcion", "aceptable",
        "esperaba un poco mas", "normal", "regular", "es lo que esperaba"
    };

    private static readonly string[] Positivas =
    {
        "excelente", "me encanta", "satisfecho", "recomend", "perfecto",
        "rapido", "superior", "calidad-precio", "supero", "eficiente", "contento"
    };

    public string Clasificar(string? comentario)
    {
        var texto = Normalizar(comentario);

        if (Negativas.Any(texto.Contains)) return "Negativa";
        if (Neutras.Any(texto.Contains)) return "Neutra";
        if (Positivas.Any(texto.Contains)) return "Positiva";
        return "Neutra";
    }

    // Convierte la tabla de clasificaciones en un diccionario: nombre -> id.
    public static Dictionary<string, int> ObtenerIds(DataTable clasificaciones) =>
        clasificaciones.Rows.Cast<DataRow>()
            .ToDictionary(f => (string)f["NombreClasificacion"], f => (int)f["IdClasificacion"]);

    // Llena la columna IdClasificacion de cada fila según su comentario.
    public void Aplicar(DataTable tabla, Dictionary<string, int> ids)
    {
        foreach (DataRow fila in tabla.Rows)
            fila["IdClasificacion"] = ids[Clasificar(fila["Comentario"] as string)];
    }

    // Pasa a minúsculas y quita las tildes para comparar sin problemas.
    private static string Normalizar(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return "";
        var sb = new StringBuilder();
        foreach (var c in texto.ToLowerInvariant().Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        return sb.ToString();
    }
}