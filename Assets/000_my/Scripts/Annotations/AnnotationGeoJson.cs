using System;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Artemis.Annotations
{
    /// <summary>
    /// Converte le annotazioni di un luogo in GeoJSON con coordinate in EPSG:32632 (WGS 84 / UTM 32N),
    /// da aprire direttamente in QGIS. Si scrive accanto all'export D9.2, che resta com'è: quello è
    /// il formato del progetto, con le coordinate locali della mesh; questo è la stessa cosa sulla carta.
    ///
    /// LA CATENA DELLE COORDINATE
    ///  1. Sul server ogni punto è LOCALE alla mesh del luogo (frame). frame.TransformPoint lo porta
    ///     nel mondo Unity: in questo passo entrano le rotazioni dei transform (X -90 dell'import e la
    ///     rotazione attorno all'alto che allinea mesh e splat al nord), senza doverle ricopiare a mano.
    ///     Se un giorno si ritocca l'allineamento di una scena, l'export lo segue da solo.
    ///  2. Il mondo Unity del luogo è allineato al nord: +X est, +Z nord, +Y alto, e l'origine (0,0,0)
    ///     è l'origine del rilievo, di cui conosciamo le coordinate EPSG:32632. Quindi
    ///     E = E0 + x, N = N0 + z, quota = H0 + y.
    ///  3. Se l'allineamento è al nord VERO e non a quello della griglia UTM, fra i due c'è la
    ///     convergenza del meridiano (circa 1,3° a Caldana, 1,1° a Bibbona): a 100 m dall'origine
    ///     sono più di 2 m di errore laterale, molto più dei 2 cm del rilievo. La si corregge con
    ///     meridianConvergenceDeg (0 se la scena è stata allineata su cartografia UTM).
    ///
    /// Non si applica il fattore di scala della proiezione (0,9999 a Caldana: 1 cm ogni 100 m),
    /// sotto la precisione del rilievo.
    ///
    /// GeoJSON con il membro "crs" EPSG:32632: lo standard attuale (RFC 7946) vorrebbe solo WGS 84
    /// in gradi, ma QGIS e GDAL leggono il "crs" e mettono il layer nel sistema giusto, senza
    /// riproiezioni. Tipi di geometria: nota ed entità Point, misura LineString, lasso Polygon; gli
    /// altri tipi senza geometria (le loro proprietà restano). Coordinate 3D: est, nord, quota.
    /// Negli attributi autore e testo sono separati come nell'app (firma AuthorTag): author è il
    /// nickname, author_colour il colore dell'avatar quando ha scritto, description il testo senza firma.
    /// </summary>
    public static class AnnotationGeoJson
    {
        public static string Build(AnnotationDto[] list, Transform frame, AnnotationConfig.Place place,
                                   double meridianConvergenceDeg, string scene)
        {
            var sb = new StringBuilder();
            sb.Append("{\"type\":\"FeatureCollection\",\"name\":").Append(Json.Str(scene));
            sb.Append(",\"crs\":{\"type\":\"name\",\"properties\":{\"name\":\"urn:ogc:def:crs:EPSG::32632\"}}");
            sb.Append(",\"features\":[");
            bool first = true;
            foreach (var a in list ?? Array.Empty<AnnotationDto>())
            {
                if (a == null) continue;
                if (!first) sb.Append(',');
                first = false;
                sb.Append("{\"type\":\"Feature\",\"geometry\":");
                AppendGeometry(sb, a, frame, place, meridianConvergenceDeg);
                sb.Append(",\"properties\":{");
                sb.Append("\"id\":").Append(Json.Str(a._id));
                sb.Append(",\"scene\":").Append(Json.Str(scene));
                sb.Append(",\"type\":").Append(Json.Str(a.annotationType));
                sb.Append(",\"title\":").Append(Json.Str(a.title));
                // Autore e testo come li mostrano etichetta e scheda: la firma in testa alla descrizione
                // (AuthorTag) e' chi ha scritto davvero; senza firma vale l'autore del token.
                string author, text, colour = null;
                if (AuthorTag.TryParse(a.description, out string nick, out Color c, out string body))
                {
                    author = nick;
                    text = body;
                    colour = "#" + ColorUtility.ToHtmlStringRGB(c);
                }
                else
                {
                    author = a.creator != null ? a.creator.name : "";
                    text = a.description ?? "";
                }
                sb.Append(",\"description\":").Append(Json.Str(text));
                sb.Append(",\"author\":").Append(Json.Str(author));
                sb.Append(",\"author_colour\":").Append(Json.Str(colour));
                sb.Append(",\"group\":").Append(Json.Str(a.annotationGroupId));
                sb.Append(",\"created\":").Append(Json.Str(a.createdAt));
                sb.Append(",\"updated\":").Append(Json.Str(a.updatedAt));
                // Distanza e area si leggono dal server: sono state misurate nel mondo Unity, in metri,
                // e una traslazione con rotazione non le cambia.
                if (a.annotationType == "ENTITY" && a.entity != null)
                    sb.Append(",\"entity_type\":").Append(Json.Str(a.entity.type));
                if (a.annotationType == "MEASUREMENT" && a.measurement != null)
                    sb.Append(",\"distance_m\":").Append(Json.Num(a.measurement.distance));
                if (a.annotationType == "LASSO" && a.lasso != null)
                    sb.Append(",\"area_m2\":").Append(Json.Num(a.lasso.surface));
                sb.Append("}}");
            }
            sb.Append("]}");
            return sb.ToString();
        }

        private static void AppendGeometry(StringBuilder sb, AnnotationDto a, Transform frame,
                                           AnnotationConfig.Place place, double conv)
        {
            string t = a.annotationType;
            if (t == "POI" && a.poi != null && a.poi.position != null)
            {
                sb.Append("{\"type\":\"Point\",\"coordinates\":");
                AppendCoord(sb, a.poi.position, frame, place, conv);
                sb.Append('}');
            }
            else if (t == "ENTITY" && a.entity != null && a.entity.position != null)
            {
                sb.Append("{\"type\":\"Point\",\"coordinates\":");
                AppendCoord(sb, a.entity.position, frame, place, conv);
                sb.Append('}');
            }
            else if (t == "MEASUREMENT" && a.measurement != null && a.measurement.points != null && a.measurement.points.Length >= 2)
            {
                sb.Append("{\"type\":\"LineString\",\"coordinates\":[");
                AppendPoints(sb, a.measurement.points, frame, place, conv, false);
                sb.Append("]}");
            }
            else if (t == "LASSO" && a.lasso != null && a.lasso.points != null && a.lasso.points.Length >= 3)
            {
                // Il poligono GeoJSON è un anello chiuso: il primo punto si ripete in fondo.
                sb.Append("{\"type\":\"Polygon\",\"coordinates\":[[");
                AppendPoints(sb, a.lasso.points, frame, place, conv, true);
                sb.Append("]]}");
            }
            else sb.Append("null");
        }

        private static void AppendPoints(StringBuilder sb, PointDto[] pts, Transform frame,
                                         AnnotationConfig.Place place, double conv, bool close)
        {
            bool first = true;
            foreach (var p in pts)
            {
                if (p == null || p.position == null) continue;
                if (!first) sb.Append(',');
                first = false;
                AppendCoord(sb, p.position, frame, place, conv);
            }
            if (close && pts[0] != null && pts[0].position != null)
            {
                sb.Append(',');
                AppendCoord(sb, pts[0].position, frame, place, conv);
            }
        }

        private static void AppendCoord(StringBuilder sb, Vec3Dto local, Transform frame,
                                        AnnotationConfig.Place place, double conv)
        {
            ToUtm(local.ToVector3(), frame, place, conv, out double e, out double n, out double h);
            sb.Append('[').Append(F(e)).Append(',').Append(F(n)).Append(',').Append(F(h)).Append(']');
        }

        /// <summary>
        /// Da coordinate locali della mesh a EPSG:32632. In double: un float a 4,75 milioni di metri
        /// (il nord di Caldana) ha passi di mezzo metro.
        /// La convergenza è quella che dà PROJ (positiva a est del meridiano centrale, 9° E): lì il
        /// nord vero ha azimut di griglia -γ, cioè un vettore della scena va ruotato di γ in senso
        /// antiorario per passare alla griglia.
        /// </summary>
        public static void ToUtm(Vector3 local, Transform frame, AnnotationConfig.Place place, double convDeg,
                                 out double e, out double n, out double h)
        {
            Vector3 w = frame.TransformPoint(local);
            double g = convDeg * Math.PI / 180.0;
            double c = Math.Cos(g), s = Math.Sin(g);
            e = place.originEasting + w.x * c - w.z * s;
            n = place.originNorthing + w.x * s + w.z * c;
            h = place.originHeight + w.y;
        }

        private static string F(double v) => v.ToString("F3", CultureInfo.InvariantCulture);   // millimetri
    }
}
