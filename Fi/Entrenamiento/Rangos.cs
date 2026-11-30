using System;
using System.Collections.Generic;

/// <summary>
/// Rangos logicos de un agente entrenable: caja [Min, Max] por parametro + invariantes "x[A] + Margen &lt;= x[B]".
/// Ningun vector sale del laboratorio sin pasar Validar().
/// </summary>
public abstract class Rangos
{
    private readonly List<(int A, int B, double Margen)> _invariantes = new List<(int A, int B, double Margen)>();
    private readonly string[] _nombres;

    public int N { get; }
    public double[] Min { get; }
    public double[] Max { get; }
    public double[] Baseline { get; }

    protected Rangos(double[] baseline, (string Nombre, double Min, double Max)[] caja)
    {
        if (baseline == null || baseline.Length != caja.Length)
            throw new ArgumentException($"El baseline debe tener {caja.Length} valores (tiene {baseline?.Length ?? 0}).");
        N = caja.Length;
        Baseline = (double[])baseline.Clone();
        Min = new double[N];
        Max = new double[N];
        _nombres = new string[N];
        for (int i = 0; i < N; i++) (_nombres[i], Min[i], Max[i]) = caja[i];
    }

    /// <summary>Agrega la invariante x[a] + margen &lt;= x[b].</summary>
    protected void Exigir(int a, int b, double margen = 0.0) => _invariantes.Add((a, b, margen));

    /// <summary>Vector NUEVO recortado a la caja y proyectado sobre las invariantes violadas.</summary>
    public double[] Reparar(double[] theta)
    {
        var x = new double[N];
        for (int i = 0; i < N; i++)
            x[i] = Math.Clamp(double.IsFinite(theta[i]) ? theta[i] : Baseline[i], Min[i], Max[i]);
        for (int pasada = 0; pasada < 500; pasada++)
        {
            bool cambio = false;
            foreach (var (a, b, mg) in _invariantes)
            {
                if (x[a] + mg <= x[b]) continue;
                // Proyeccion simetrica sobre x[b] - x[a] = mg; si la caja la impide, se ajusta el otro lado.
                double m = 0.5 * (x[a] + x[b]);
                double na = Math.Clamp(m - mg / 2, Min[a], Max[a]);
                double nb = Math.Clamp(m + mg / 2, Min[b], Max[b]);
                if (na + mg > nb) nb = Math.Clamp(na + mg, Min[b], Max[b]);
                if (na + mg > nb) na = Math.Clamp(nb - mg, Min[a], Max[a]);
                x[a] = na;
                x[b] = nb;
                cambio = true;
            }
            if (!cambio) break;
        }
        return x;
    }

    /// <summary>Lista de violaciones (vacia = vector valido).</summary>
    public List<string> Validar(double[] theta, double tolerancia = 1e-9)
    {
        var errores = new List<string>();
        if (theta == null || theta.Length != N) { errores.Add($"Longitud distinta de {N}."); return errores; }
        for (int i = 0; i < N; i++)
            if (!double.IsFinite(theta[i]) || theta[i] < Min[i] - tolerancia || theta[i] > Max[i] + tolerancia)
                errores.Add($"[{i}] {_nombres[i]}={theta[i]:F4} fuera de [{Min[i]:F4}, {Max[i]:F4}]");
        foreach (var (a, b, mg) in _invariantes)
            if (theta[a] + mg > theta[b] + 1e-6) errores.Add($"Invariante rota: {_nombres[a]} + {mg} <= {_nombres[b]}");
        return errores;
    }

    /// <summary>Del espacio real al normalizado [0,1]^n de CMA-ES.</summary>
    public double[] A01(double[] theta)
    {
        var z = new double[N];
        for (int i = 0; i < N; i++)
        {
            double ancho = Max[i] - Min[i];
            z[i] = ancho < 1e-12 ? 0.5 : SepCma.Clamp01((theta[i] - Min[i]) / ancho);
        }
        return z;
    }

    public double[] DeA01(double[] z)
    {
        var t = new double[N];
        for (int i = 0; i < N; i++) t[i] = Min[i] + SepCma.Clamp01(z[i]) * (Max[i] - Min[i]);
        return t;
    }
}

/// <summary>
/// 28 parametros de FI: 0..5 curva preflop | 6..12 preflop | 13..18 postflop | 19..22 GTO/MDF y mezcla | 23..27 torneo y mesas cortas.
/// </summary>
public sealed class RangosFI : Rangos
{
    private static readonly (string, double, double)[] Caja =
    {
        ("PreflopEscala", 0.70, 1.35), ("PreflopSesgo", -0.15, 0.15), ("PreflopCurvatura", 0.75, 1.40),
        ("BonusSuited", 0.00, 0.08), ("BonusPareja", 0.00, 0.10), ("BonusConectividad", 0.00, 0.06),
        ("AperturaBase", 0.48, 0.72), ("AperturaPendientePos", 0.00, 0.25), ("TresBetBase", 0.52, 0.75),
        ("TresBetExtraSubida", 0.00, 0.10), ("CallSubidaBase", 0.42, 0.66), ("CallSubidaExtraSubida", 0.00, 0.10),
        ("EquidadMinTresBet", 0.30, 0.75), ("PisoRaisePostflop", 0.30, 0.75), ("MargenRaiseNeutral", 0.00, 0.30),
        ("BluffCatchManiaco", 0.00, 0.15), ("BluffCatchAgresivo", 0.00, 0.10), ("ImpliedOddsFlop", 0.00, 0.10),
        ("ImpliedOddsTurn", 0.00, 0.08), ("PesoMdfBase", 0.00, 1.00), ("RadioExploitMax", 0.00, 1.00),
        ("EscalaMuestraConfianza", 0.50, 20.0), ("FrecuenciaSemiBluffMdf", 0.00, 1.00), ("SensibilidadIcmTopN", 0.00, 0.25),
        ("AgresionMesaFinal", 0.00, 0.25), ("FactorRectaFinal", 0.00, 2.00), ("AmplitudRangoShortHanded", 0.00, 0.20),
        ("DefensaCiegasHeadsUp", 0.00, 0.15),
    };

    public RangosFI(double[] baseline) : base(baseline, Caja) => Exigir(10, 8, 0.02); // TresBetBase >= CallSubidaBase + 0.02
}

/// <summary>11 parametros de PokerDaemon (congelados y fuera del vector: PresupuestoMs, la tabla Preflop169 y la MLP postflop).</summary>
public sealed class RangosPokerDaemon : Rangos
{
    private static readonly (string, double, double)[] Caja =
    {
        ("KExploracion (UCB1)", 0.20, 1.50), ("FactorSigma", 0.50, 2.00),
        ("tB preflop (apostar)", 0.00, 0.98), ("tR preflop (subir)", 0.00, 0.98), ("tC preflop (seguir)", 0.00, 0.98),
        ("tB postflop (apostar)", 0.00, 0.98), ("tR postflop (subir)", 0.00, 0.98), ("tC postflop (seguir)", 0.00, 0.98),
        ("Pendiente pot odds", 0.10, 1.50), ("tau preflop", 0.01, 0.35), ("tau postflop", 0.01, 0.35),
    };

    public RangosPokerDaemon(double[] baseline) : base(baseline, Caja)
    {
        // tC <= tR <= tB por calle: solo se exige donde el baseline ya lo cumple.
        foreach (var (a, b) in new[] { (4, 3), (3, 2), (7, 6), (6, 5) })
            if (baseline[a] <= baseline[b]) Exigir(a, b);
    }
}
