using System;
using System.Collections.Generic;

/// <summary>
/// Rangos logicos de los 11 parametros entrenables de PokerDaemon (region // &lt;AUTO-PESOS&gt; de Agents/PokerDaemon.cs).
/// Congelados (NO estan en el vector): PresupuestoMs = 180, la tabla Preflop169 (Monte Carlo offline) y la MLP postflop 27-24-1.
///
///  [0]  KExploracion  constante UCB1 sobre el rango de recompensas: &lt; 0.2 casi no explora, &gt; 1.5 es busqueda casi uniforme.
///  [1]  FactorSigma   escala de la incertidumbre del corte de clasificacion: 0.5 = muy centrado en el puesto, 2 = casi fichas (EV).
///  [2..10] Modelo de rivales (sigmoides suaves):
///       umbrales tB (apostar), tR (subir), tC (seguir) preflop y postflop: son fuerzas (equity vs 1 mano) -> [0, 0.98];
///       pendiente de pot odds del umbral de seguir postflop: [0.10, 1.50];
///       temperaturas τ pre / τ post: &lt; 0.01 es un escalon duro (verosimilitud 0/1), &gt; 0.35 es casi ruido -> [0.01, 0.35].
/// Orden logico tC &lt;= tR &lt;= tB: se exige SOLO en las calles donde el baseline lo cumple (ver Discrepancias).
/// </summary>
public sealed class RangosPokerDaemon : RangosAcotados
{
    public const int Total = 11;
    public const int IKExploracion = 0, IFactorSigma = 1;
    public const int ITbPre = 2, ITrPre = 3, ITcPre = 4, ITbPost = 5, ITrPost = 6, ITcPost = 7, IPendientePotOdds = 8, ITauPre = 9, ITauPost = 10;

    public static readonly (string Nombre, double Min, double Max)[] Caja =
    {
        ("KExploracion (UCB1)",               0.20, 1.50), // 0
        ("FactorSigma (utilidad de torneo)",  0.50, 2.00), // 1
        ("Modelo tB preflop (apostar)",       0.00, 0.98), // 2
        ("Modelo tR preflop (subir)",         0.00, 0.98), // 3
        ("Modelo tC preflop (seguir)",        0.00, 0.98), // 4
        ("Modelo tB postflop (apostar)",      0.00, 0.98), // 5
        ("Modelo tR postflop (subir)",        0.00, 0.98), // 6
        ("Modelo tC postflop (seguir)",       0.00, 0.98), // 7
        ("Modelo pendiente pot odds",         0.10, 1.50), // 8
        ("Modelo tau preflop",                0.01, 0.35), // 9
        ("Modelo tau postflop",               0.01, 0.35), // 10
    };

    /// <summary>Invariantes de orden que el baseline NO cumple y por eso no se exigen (se informan en --verificar).</summary>
    public readonly List<string> Discrepancias = new List<string>();

    public override string Agente => "PokerDaemon";

    public RangosPokerDaemon(double[] baseline) : base(baseline, Caja)
    {
        foreach (var (a, b) in new[] { (ITcPre, ITrPre), (ITrPre, ITbPre), (ITcPost, ITrPost), (ITrPost, ITbPost) })
        {
            if (baseline[a] <= baseline[b]) Exigir(a, b);
            else Discrepancias.Add($"{Nombre(a)}={baseline[a]:F2} > {Nombre(b)}={baseline[b]:F2} en el baseline: invariante no exigida");
        }
    }
}
