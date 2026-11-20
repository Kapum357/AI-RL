using System;
using System.Collections.Generic;

/// <summary>
/// Rangos con sentido para los 182 parametros de FI y reparacion del orden de la tabla preflop (antes Rangos.cs; misma logica).
/// Layout (ver Agents/FI.cs): 0..168 preflop 13x13 | 169..181 umbrales tacticos (FI ya no tiene red neuronal).
/// Indice preflop: pareja r*13+r, suited lo*13+hi, offsuit hi*13+lo (r = 0 para el 2, 12 para el As).
/// </summary>
public sealed class RangosFI : IRangosAgente
{
    public const int Total = 182;
    public const int OffsetEscalares = 169;
    public const double DeltaPreflop = 0.10;
    public const double MargenTresBetSobreCall = 0.02;

    // Rangos de los 13 umbrales tacticos (indices 169..181), en el mismo orden que FI.cs.
    public static readonly (string Nombre, double Min, double Max)[] Escalares =
    {
        ("Apertura base",                 0.40, 0.80), // 169
        ("Apertura pendiente posicion",   0.00, 0.35), // 170
        ("3-bet base",                    0.60, 0.92), // 171
        ("3-bet extra por subida",        0.00, 0.15), // 172
        ("Call subida base",              0.40, 0.80), // 173
        ("Call subida extra por subida",  0.00, 0.15), // 174
        ("Equidad minima 3-bet",          0.35, 0.75), // 175
        ("Piso umbral raise postflop",    0.35, 0.75), // 176
        ("Margen raise sobre neutral",    0.00, 0.30), // 177
        ("Bluff-catch vs maniaco",        0.00, 0.15), // 178
        ("Bluff-catch vs agresivo",       0.00, 0.10), // 179
        ("Implied odds flop",             0.00, 0.10), // 180
        ("Implied odds turn",             0.00, 0.08), // 181
    };

    public string Agente => "FI";
    public int N => Total;
    public double[] Min { get; } = new double[Total];
    public double[] Max { get; } = new double[Total];
    public double[] Baseline { get; }
    /// <summary>Aristas de orden preflop + la restriccion 3-bet >= call + margen.</summary>
    public int Invariantes => _orden.Count + 1;

    // Aristas de orden preflop (a <= b) que el baseline cumple; solo se exigen esas.
    private readonly List<(int A, int B)> _orden = new List<(int A, int B)>();
    public int AristasOrden => _orden.Count;

    public RangosFI(double[] baseline)
    {
        if (baseline == null || baseline.Length != Total)
            throw new ArgumentException($"El baseline debe tener {Total} valores.");
        Baseline = (double[])baseline.Clone();

        for (int i = 0; i < OffsetEscalares; i++)
        {
            Min[i] = Math.Max(0.0, baseline[i] - DeltaPreflop);
            Max[i] = Math.Min(1.0, baseline[i] + DeltaPreflop);
        }
        for (int k = 0; k < Escalares.Length; k++)
        {
            Min[OffsetEscalares + k] = Escalares[k].Min;
            Max[OffsetEscalares + k] = Escalares[k].Max;
        }

        foreach (var (a, b) in AristasCandidatas())
            if (baseline[a] <= baseline[b]) _orden.Add((a, b));
    }

    public static int Pareja(int r) => r * 13 + r;
    public static int Suited(int x, int y) => Math.Min(x, y) * 13 + Math.Max(x, y);
    public static int Offsuit(int x, int y) => Math.Max(x, y) * 13 + Math.Min(x, y);

    /// <summary>Relaciones de dominancia clasicas: "a no puede valer mas que b".</summary>
    public static IEnumerable<(int A, int B)> AristasCandidatas()
    {
        for (int r = 0; r < 12; r++) yield return (Pareja(r), Pareja(r + 1));           // 22 <= 33 <= ... <= AA
        for (int hi = 1; hi < 13; hi++)
            for (int lo = 0; lo < hi; lo++)
            {
                yield return (Offsuit(hi, lo), Suited(hi, lo));                              // XYo <= XYs
                if (lo + 1 < hi)
                {
                    yield return (Suited(hi, lo), Suited(hi, lo + 1));                       // mejor kicker, suited
                    yield return (Offsuit(hi, lo), Offsuit(hi, lo + 1));                     // mejor kicker, offsuit
                }
                if (hi + 1 < 13)
                {
                    yield return (Suited(hi, lo), Suited(hi + 1, lo));                       // mejor carta alta, suited
                    yield return (Offsuit(hi, lo), Offsuit(hi + 1, lo));                     // mejor carta alta, offsuit
                }
            }
    }

    /// <summary>Recorta a la caja, fuerza 3-bet >= call + margen y repara el orden preflop. Devuelve un vector nuevo.</summary>
    public double[] Reparar(double[] theta)
    {
        var x = new double[Total];
        for (int i = 0; i < Total; i++)
        {
            double v = double.IsNaN(theta[i]) ? Baseline[i] : theta[i];
            x[i] = Clamp(v, Min[i], Max[i]);
        }

        // Proyeccion iterativa sobre las aristas violadas (promedio de la pareja + recorte a la caja).
        for (int pasada = 0; pasada < 500; pasada++)
        {
            bool cambio = false;
            foreach (var (a, b) in _orden)
            {
                if (x[a] <= x[b]) continue;
                double m = 0.5 * (x[a] + x[b]);
                double na = Clamp(m, Min[a], Max[a]);
                double nb = Clamp(m, Min[b], Max[b]);
                if (na > nb) { na = nb = Clamp(m, Math.Max(Min[a], Min[b]), Math.Min(Max[a], Max[b])); }
                x[a] = na; x[b] = nb;
                cambio = true;
            }
            if (!cambio) break;
        }

        int i3 = OffsetEscalares + 2, iC = OffsetEscalares + 4;
        if (x[i3] < x[iC] + MargenTresBetSobreCall)
        {
            double m = 0.5 * (x[i3] + x[iC]);
            x[i3] = Clamp(m + MargenTresBetSobreCall / 2, Min[i3], Max[i3]);
            x[iC] = Clamp(x[i3] - MargenTresBetSobreCall, Min[iC], Max[iC]);
        }
        return x;
    }

    /// <summary>Lista de violaciones (vacia = vector valido).</summary>
    public List<string> Validar(double[] theta, double tolerancia = 1e-9)
    {
        var errores = new List<string>();
        if (theta == null || theta.Length != Total) { errores.Add($"Longitud distinta de {Total}."); return errores; }
        for (int i = 0; i < Total; i++)
        {
            if (double.IsNaN(theta[i]) || double.IsInfinity(theta[i])) errores.Add($"[{i}] no es finito");
            else if (theta[i] < Min[i] - tolerancia || theta[i] > Max[i] + tolerancia)
                errores.Add($"[{i}]={theta[i]:F4} fuera de [{Min[i]:F4}, {Max[i]:F4}] ({NombreParametro(i)})");
        }
        foreach (var (a, b) in _orden)
            if (theta[a] > theta[b] + 1e-6) errores.Add($"Orden preflop roto: {NombreParametro(a)}={theta[a]:F4} > {NombreParametro(b)}={theta[b]:F4}");
        if (theta[OffsetEscalares + 2] + 1e-6 < theta[OffsetEscalares + 4] + MargenTresBetSobreCall)
            errores.Add("Umbral 3-bet menor que umbral de call + margen");
        return errores;
    }

    public string Nombre(int i) => NombreParametro(i);

    public static string NombreParametro(int i)
    {
        if (i < OffsetEscalares)
        {
            int f = i / 13, c = i % 13;
            const string R = "23456789TJQKA";
            if (f == c) return $"{R[f]}{R[f]}";
            return f < c ? $"{R[c]}{R[f]}s" : $"{R[f]}{R[c]}o";
        }
        return Escalares[i - OffsetEscalares].Nombre;
    }

    private static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
}
