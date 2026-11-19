using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

/// <summary>Estado completo del entrenamiento v2 (se guarda tras cada generacion; permite reanudar).</summary>
public sealed class EstadoV2
{
    public int Version = 2;
    public int SemillaBase;
    public int Ciclo;            // ciclo en curso (1..)
    public int GenEnCiclo;       // generaciones ya hechas dentro del ciclo en curso
    public int GensPorCiclo;
    public int MesasPorCandidato;
    public double MesasPorSegundo;
    public double MinutosTotales;
    public SepCma Cma;
    public double[] Campeon;
    public int CicloCampeon;
    public int Promociones;
    public int CiclosSinPromocion;
    public int ConsecutivosPeores;
    public bool Terminado;
    public string MotivoParada;
    public List<double> FitnessCiclo = new List<double>();
    public List<RegistroCiclo> Historial = new List<RegistroCiclo>();
    public Certificacion Cert;

    private static readonly JsonSerializerOptions Opciones = new JsonSerializerOptions { IncludeFields = true, WriteIndented = true };

    public void Guardar(string ruta) => EscrituraSegura.Escribir(ruta, JsonSerializer.Serialize(this, Opciones));

    public static EstadoV2 Cargar(string ruta)
    {
        // Si el archivo principal quedo truncado (corte a mitad de escritura), se usa la copia anterior.
        foreach (var candidato in new[] { ruta, ruta + ".bak" })
        {
            try { if (File.Exists(candidato)) return JsonSerializer.Deserialize<EstadoV2>(File.ReadAllText(candidato), Opciones); }
            catch (JsonException) { Console.WriteLine($"[Aviso] {Path.GetFileName(candidato)} esta danado; pruebo la copia anterior."); }
        }
        throw new InvalidDataException("No se pudo leer estado.json ni estado.json.bak. Usa --reiniciar para empezar de cero.");
    }

    public static double[] CargarVector(string ruta) => JsonSerializer.Deserialize<double[]>(File.ReadAllText(ruta));
    public static void GuardarVector(string ruta, double[] v) => EscrituraSegura.Escribir(ruta, JsonSerializer.Serialize(v, Opciones));
}

public sealed class RegistroCiclo
{
    public int Ciclo;
    public double Minutos;
    public double FitnessEntreno;
    public double PasoMedio;
    public double PasoMax;
    public int MesasPorLineup;
    public Pareada VsCampeon;
    public Pareada VsBaseline;
    public bool Promovido;
    public string Estado;
}

public sealed class Certificacion
{
    public int MesasPorLineup;
    public Pareada CampeonVsBaseline;
    public string Elegido;
    public double Minutos;
}

/// <summary>Comparacion pareada (mismas mesas) de la tasa de clasificacion de A contra B.</summary>
public sealed class Pareada
{
    public List<string> Lineups = new List<string>();
    public List<int> Mesas = new List<int>();
    public List<double> ClasifA = new List<double>();
    public List<double> ClasifB = new List<double>();
    public List<double> Diff = new List<double>();
    public List<double> SE = new List<double>();
    public double DiffMedia;
    public double SEMedia;
    public double Z;

    public static Pareada Calcular(List<byte>[] a, List<byte>[] b, IReadOnlyList<string> nombres)
    {
        var p = new Pareada();
        double sumaVar = 0;
        for (int l = 0; l < a.Length; l++)
        {
            int n = Math.Min(a[l].Count, b[l].Count);
            double media = 0, mediaA = 0, mediaB = 0;
            for (int i = 0; i < n; i++) { media += a[l][i] - b[l][i]; mediaA += a[l][i]; mediaB += b[l][i]; }
            media /= Math.Max(1, n); mediaA /= Math.Max(1, n); mediaB /= Math.Max(1, n);
            double var = 0;
            for (int i = 0; i < n; i++) { double d = a[l][i] - b[l][i] - media; var += d * d; }
            var = n > 1 ? var / (n - 1) : 0.25;
            double se = Math.Sqrt(var / Math.Max(1, n));
            p.Lineups.Add(nombres[l]); p.Mesas.Add(n);
            p.ClasifA.Add(mediaA); p.ClasifB.Add(mediaB); p.Diff.Add(media); p.SE.Add(se);
            sumaVar += se * se;
        }
        int L = a.Length;
        p.DiffMedia = p.Diff.Average();
        p.SEMedia = Math.Sqrt(sumaVar) / L;
        p.Z = p.SEMedia > 1e-12 ? p.DiffMedia / p.SEMedia : (Math.Abs(p.DiffMedia) < 1e-12 ? 0.0 : Math.Sign(p.DiffMedia) * 99.0);
        return p;
    }

    /// <summary>true si en algun lineup A es peor que B por mas de k errores estandar.</summary>
    public bool AlgunLineupPeor(double k)
    {
        for (int l = 0; l < Diff.Count; l++)
            if (Diff[l] < -k * Math.Max(SE[l], 1e-9) && Diff[l] < 0) return true;
        return false;
    }
}

/// <summary>Escritura atomica (temporal + reemplazo) con reintentos: OneDrive o el antivirus pueden bloquear el archivo un instante.</summary>
public static class EscrituraSegura
{
    public static void Escribir(string ruta, string contenido, System.Text.Encoding codificacion = null)
    {
        codificacion = codificacion ?? new System.Text.UTF8Encoding(false);
        string tmp = ruta + ".tmp";
        for (int intento = 1; ; intento++)
        {
            try
            {
                File.WriteAllText(tmp, contenido, codificacion);
                if (File.Exists(ruta)) File.Replace(tmp, ruta, ruta + ".bak");
                else File.Move(tmp, ruta);
                return;
            }
            catch (IOException) when (intento < 8) { System.Threading.Thread.Sleep(250 * intento); }
            catch (UnauthorizedAccessException) when (intento < 8) { System.Threading.Thread.Sleep(250 * intento); }
        }
    }
}
