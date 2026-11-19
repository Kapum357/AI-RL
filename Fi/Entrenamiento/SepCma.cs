using System;
using System.Linq;

/// <summary>
/// sep-CMA-ES (covarianza diagonal, Ros &amp; Hansen 2008) que trabaja en el espacio normalizado [0,1]^n.
/// Maximiza. El estado es serializable (propiedades publicas) para reanudar entre sesiones.
/// </summary>
public sealed class SepCma
{
    public int N { get; set; }
    public int Lambda { get; set; }
    public int Generacion { get; set; }
    public double Sigma { get; set; }
    public double[] Media { get; set; }
    public double[] C { get; set; }   // diagonal de la covarianza
    public double[] Pc { get; set; }
    public double[] Ps { get; set; }

    public SepCma() { }

    public static SepCma Crear(double[] media01, double[] sigmaPorCoordenada, int lambda = 0)
    {
        int n = media01.Length;
        var cma = new SepCma
        {
            N = n,
            Lambda = lambda > 0 ? lambda : 4 + (int)Math.Floor(3 * Math.Log(n)),
            Sigma = 1.0,
            Media = (double[])media01.Clone(),
            C = sigmaPorCoordenada.Select(s => s * s).ToArray(),
            Pc = new double[n],
            Ps = new double[n],
        };
        return cma;
    }

    private int Mu => Lambda / 2;

    private double[] Pesos()
    {
        var w = new double[Mu];
        for (int i = 0; i < Mu; i++) w[i] = Math.Log(Mu + 0.5) - Math.Log(i + 1);
        double s = w.Sum();
        for (int i = 0; i < Mu; i++) w[i] /= s;
        return w;
    }

    /// <summary>Paso tipico actual por coordenada (sigma * sqrt(C_i)).</summary>
    public double PasoMaximo() => Sigma * Math.Sqrt(C.Max());
    public double PasoMedio() => Sigma * C.Average(c => Math.Sqrt(c));

    /// <summary>Muestra lambda puntos en [0,1]^n (recortados a la caja).</summary>
    public double[][] Muestrear(Random rng)
    {
        var pts = new double[Lambda][];
        for (int k = 0; k < Lambda; k++)
        {
            var x = new double[N];
            for (int i = 0; i < N; i++)
                x[i] = Clamp01(Media[i] + Sigma * Math.Sqrt(C[i]) * Normal(rng));
            pts[k] = x;
        }
        return pts;
    }

    /// <summary>Actualiza con los puntos evaluados (ya reparados, en [0,1]) y su fitness (mayor = mejor).</summary>
    public void Actualizar(double[][] puntos, double[] fitness)
    {
        int n = N;
        var w = Pesos();
        double mueff = 1.0 / w.Sum(v => v * v);
        double cs = (mueff + 2) / (n + mueff + 5);
        double ds = 1 + 2 * Math.Max(0, Math.Sqrt((mueff - 1) / (n + 1)) - 1) + cs;
        double cc = (4 + mueff / n) / (n + 4 + 2 * mueff / n);
        double factorSep = (n + 2) / 3.0;
        double c1 = Math.Min(1.0, factorSep * 2 / ((n + 1.3) * (n + 1.3) + mueff));
        double cmu = Math.Min(1 - c1, factorSep * 2 * (mueff - 2 + 1 / mueff) / ((n + 2) * (n + 2) + mueff));
        double chiN = Math.Sqrt(n) * (1 - 1.0 / (4 * n) + 1.0 / (21.0 * n * n));

        var orden = Enumerable.Range(0, puntos.Length).OrderByDescending(k => fitness[k]).ToArray();
        var nueva = new double[n];
        for (int j = 0; j < Mu; j++)
            for (int i = 0; i < n; i++) nueva[i] += w[j] * puntos[orden[j]][i];

        var yw = new double[n];
        for (int i = 0; i < n; i++) yw[i] = (nueva[i] - Media[i]) / Sigma;

        double normPs = 0;
        for (int i = 0; i < n; i++)
        {
            Ps[i] = (1 - cs) * Ps[i] + Math.Sqrt(cs * (2 - cs) * mueff) * yw[i] / Math.Sqrt(C[i]);
            normPs += Ps[i] * Ps[i];
        }
        normPs = Math.Sqrt(normPs);
        bool hsig = normPs / Math.Sqrt(1 - Math.Pow(1 - cs, 2 * (Generacion + 1))) < (1.4 + 2.0 / (n + 1)) * chiN;

        for (int i = 0; i < n; i++)
        {
            Pc[i] = (1 - cc) * Pc[i] + (hsig ? Math.Sqrt(cc * (2 - cc) * mueff) * yw[i] : 0.0);
            double rankMu = 0;
            for (int j = 0; j < Mu; j++)
            {
                double y = (puntos[orden[j]][i] - Media[i]) / Sigma;
                rankMu += w[j] * y * y;
            }
            C[i] = (1 - c1 - cmu) * C[i]
                   + c1 * (Pc[i] * Pc[i] + (hsig ? 0.0 : cc * (2 - cc) * C[i]))
                   + cmu * rankMu;
            C[i] = Math.Max(C[i], 1e-12);
        }

        Sigma *= Math.Exp(Math.Min(1.0, (cs / ds) * (normPs / chiN - 1)));
        Sigma = Math.Min(Sigma, 2.0);
        Media = nueva;
        Generacion++;
    }

    public static double Clamp01(double v) => v < 0 ? 0 : (v > 1 ? 1 : v);

    public static double Normal(Random rng)
    {
        double u1 = 1.0 - rng.NextDouble();
        double u2 = 1.0 - rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}
