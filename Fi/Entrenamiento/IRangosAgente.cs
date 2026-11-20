using System;
using System.Collections.Generic;

/// <summary>
/// Contrato comun de los rangos logicos de un agente entrenable: caja [Min, Max] por parametro, invariantes de orden,
/// reparacion (proyeccion a la zona factible) y validacion. Ningun vector sale del laboratorio sin pasar Validar().
/// </summary>
public interface IRangosAgente
{
    string Agente { get; }
    int N { get; }
    double[] Min { get; }
    double[] Max { get; }
    double[] Baseline { get; }

    /// <summary>Numero de invariantes de orden exigidas (ademas de la caja).</summary>
    int Invariantes { get; }

    /// <summary>Devuelve un vector NUEVO dentro de la caja y que cumple todas las invariantes.</summary>
    double[] Reparar(double[] theta);

    /// <summary>Lista de violaciones (vacia = vector valido).</summary>
    List<string> Validar(double[] theta, double tolerancia = 1e-9);

    string Nombre(int i);
}

/// <summary>Conversion entre el espacio real de parametros y el espacio normalizado [0,1]^n de CMA-ES.</summary>
public static class Espacio01
{
    public static double[] A01(double[] theta, IRangosAgente r)
    {
        var z = new double[theta.Length];
        for (int i = 0; i < z.Length; i++)
        {
            double ancho = r.Max[i] - r.Min[i];
            z[i] = ancho < 1e-12 ? 0.5 : SepCma.Clamp01((theta[i] - r.Min[i]) / ancho);
        }
        return z;
    }

    public static double[] DeA01(double[] z, IRangosAgente r)
    {
        var t = new double[z.Length];
        for (int i = 0; i < t.Length; i++) t[i] = r.Min[i] + SepCma.Clamp01(z[i]) * (r.Max[i] - r.Min[i]);
        return t;
    }
}

/// <summary>
/// Rangos genericos: caja por parametro + aristas de orden "x[A] + Margen &lt;= x[B]".
/// La reparacion recorta a la caja y proyecta iterativamente sobre las aristas violadas.
/// </summary>
public abstract class RangosAcotados : IRangosAgente
{
    protected readonly List<(int A, int B, double Margen)> Aristas = new List<(int A, int B, double Margen)>();
    private readonly string[] _nombres;

    public abstract string Agente { get; }
    public int N { get; }
    public double[] Min { get; }
    public double[] Max { get; }
    public double[] Baseline { get; }
    public int Invariantes => Aristas.Count;

    protected RangosAcotados(double[] baseline, (string Nombre, double Min, double Max)[] caja)
    {
        if (baseline == null || baseline.Length != caja.Length)
            throw new ArgumentException($"El baseline debe tener {caja.Length} valores (tiene {baseline?.Length ?? 0}).");
        N = caja.Length;
        Baseline = (double[])baseline.Clone();
        Min = new double[N];
        Max = new double[N];
        _nombres = new string[N];
        for (int i = 0; i < N; i++)
        {
            if (!(caja[i].Min <= caja[i].Max)) throw new ArgumentException($"Caja invalida en [{i}] {caja[i].Nombre}.");
            Min[i] = caja[i].Min;
            Max[i] = caja[i].Max;
            _nombres[i] = caja[i].Nombre;
        }
    }

    /// <summary>Agrega la invariante x[a] + margen &lt;= x[b] (comprueba que la caja la permite).</summary>
    protected void Exigir(int a, int b, double margen = 0.0)
    {
        if (Min[a] + margen > Max[b] + 1e-12)
            throw new ArgumentException($"Invariante imposible con la caja: {Nombre(a)} + {margen} <= {Nombre(b)}.");
        Aristas.Add((a, b, margen));
    }

    public string Nombre(int i) => i >= 0 && i < N ? _nombres[i] : $"#{i}";

    public double[] Reparar(double[] theta)
    {
        if (theta == null || theta.Length != N) throw new ArgumentException($"Se esperaban {N} parametros.");
        var x = new double[N];
        for (int i = 0; i < N; i++)
        {
            double v = double.IsNaN(theta[i]) || double.IsInfinity(theta[i]) ? Clamp(Baseline[i], Min[i], Max[i]) : theta[i];
            x[i] = Clamp(v, Min[i], Max[i]);
        }
        for (int pasada = 0; pasada < 500; pasada++)
        {
            bool cambio = false;
            foreach (var (a, b, mg) in Aristas)
            {
                if (x[a] + mg <= x[b]) continue;
                // Proyeccion simetrica sobre x[b] - x[a] = mg, recortada a la caja; si la caja la impide, se ajusta el otro lado.
                double m = 0.5 * (x[a] + x[b]);
                double na = Clamp(m - mg / 2, Min[a], Max[a]);
                double nb = Clamp(m + mg / 2, Min[b], Max[b]);
                if (na + mg > nb) nb = Clamp(na + mg, Min[b], Max[b]);
                if (na + mg > nb) na = Clamp(nb - mg, Min[a], Max[a]);
                x[a] = na; x[b] = nb;
                cambio = true;
            }
            if (!cambio) break;
        }
        return x;
    }

    public List<string> Validar(double[] theta, double tolerancia = 1e-9)
    {
        var errores = new List<string>();
        if (theta == null || theta.Length != N) { errores.Add($"Longitud distinta de {N}."); return errores; }
        for (int i = 0; i < N; i++)
        {
            if (double.IsNaN(theta[i]) || double.IsInfinity(theta[i])) errores.Add($"[{i}] {Nombre(i)} no es finito");
            else if (theta[i] < Min[i] - tolerancia || theta[i] > Max[i] + tolerancia)
                errores.Add($"[{i}] {Nombre(i)}={theta[i]:F4} fuera de [{Min[i]:F4}, {Max[i]:F4}]");
        }
        foreach (var (a, b, mg) in Aristas)
            if (theta[a] + mg > theta[b] + 1e-6)
                errores.Add($"Invariante rota: {Nombre(a)}={theta[a]:F4}{(mg > 0 ? $" + {mg}" : "")} > {Nombre(b)}={theta[b]:F4}");
        return errores;
    }

    protected static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
}
