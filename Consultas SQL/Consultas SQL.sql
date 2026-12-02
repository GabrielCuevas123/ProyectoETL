USE DWOpiniones;
GO

-- Vista que une las tres tablas de hechos (reseñas web, redes, encuestas)
IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = 'Reportes')
    EXEC('CREATE SCHEMA Reportes');
GO

CREATE OR ALTER VIEW Reportes.vw_Opiniones
AS
SELECT 'Web' AS Canal, IdReview AS IdOpinion, IdCliente, IdProducto, Fecha, IdClasificacion, Comentario
FROM Facts.FactWebReviews
UNION ALL
SELECT 'Red social', IdComentario, IdCliente, IdProducto, Fecha, IdClasificacion, Comentario
FROM Facts.FactSocialComments
UNION ALL
SELECT 'Encuesta', IdSurvey, IdCliente, IdProducto, Fecha, IdClasificacion, Comentario
FROM Facts.FactSurveys;
GO


-- 1. Total de comentarios procesados
SELECT COUNT(*) AS TotalComentarios
FROM Reportes.vw_Opiniones;



-- 2. Clasificación de opiniones (positivas, negativas, neutras)
SELECT c.NombreClasificacion,
       COUNT(*) AS Cantidad,
       CAST(100.0 * COUNT(*) / SUM(COUNT(*)) OVER () AS DECIMAL(5,2)) AS Porcentaje
FROM Reportes.vw_Opiniones o
JOIN Dimensiones.DimClasificacion c ON c.IdClasificacion = o.IdClasificacion
GROUP BY c.NombreClasificacion
ORDER BY Cantidad DESC;


-- 3. Cantidad de comentarios y porcentaje de satisfacción por producto
SELECT p.IdProducto, p.Nombre, p.NombreCategoria,
       COUNT(*) AS TotalComentarios,
       SUM(CASE WHEN c.NombreClasificacion = 'Positiva' THEN 1 ELSE 0 END) AS Positivos,
       CAST(100.0 * SUM(CASE WHEN c.NombreClasificacion = 'Positiva' THEN 1 ELSE 0 END)
            / COUNT(*) AS DECIMAL(5,2)) AS PorcentajeSatisfaccion
FROM Reportes.vw_Opiniones o
JOIN Dimensiones.DimProducto p ON p.IdProducto = o.IdProducto
JOIN Dimensiones.DimClasificacion c ON c.IdClasificacion = o.IdClasificacion
GROUP BY p.IdProducto, p.Nombre, p.NombreCategoria
ORDER BY TotalComentarios DESC, p.IdProducto;

-- 4. Opiniones de un producto en un rango de fechas
DECLARE @IdProducto INT = 1, @Desde DATE = '2024-01-01', @Hasta DATE = '2025-12-31';

SELECT o.Fecha, o.Canal, c.NombreClasificacion, o.Comentario
FROM Reportes.vw_Opiniones o
JOIN Dimensiones.DimClasificacion c ON c.IdClasificacion = o.IdClasificacion
WHERE o.IdProducto = @IdProducto
  AND o.Fecha BETWEEN @Desde AND @Hasta
ORDER BY o.Fecha;


-- 5. Tendencia de satisfacción por mes
SELECT DATEFROMPARTS(YEAR(o.Fecha), MONTH(o.Fecha), 1) AS Mes,
       COUNT(*) AS TotalComentarios,
       CAST(100.0 * SUM(CASE WHEN c.NombreClasificacion = 'Positiva' THEN 1 ELSE 0 END)
            / COUNT(*) AS DECIMAL(5,2)) AS PorcentajeSatisfaccion
FROM Reportes.vw_Opiniones o
JOIN Dimensiones.DimClasificacion c ON c.IdClasificacion = o.IdClasificacion
GROUP BY DATEFROMPARTS(YEAR(o.Fecha), MONTH(o.Fecha), 1)
ORDER BY Mes;