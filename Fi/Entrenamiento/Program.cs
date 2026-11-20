using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using AgentsPoker.Core;
using AgentsPoker.Core.Agents;

// =====================================================================================================
// LABORATORIO DE FI (AgentsPoker SDK v0.3.0)
//   dotnet run -c Release --project Entrenamiento -- [segundos]          -> prueba rapida A/B (original del profesor)
//   dotnet run -c Release --project Entrenamiento -- --entrenar [...]    -> entrenamiento unificado (ver Entrenador.cs)
//       --modo solo-fi | conjunto (defecto: conjunto = --agentes FI,PokerDaemon; jackpot siempre congelado)
//       --mesas-cert 250  --push  --reiniciar  --max-horas N (opcional; por defecto sin limite: converge FI)
//   dotnet run -c Release --project Entrenamiento -- --verificar         -> autoprueba de rangos de FI, PokerDaemon y jackpot
//   dotnet run -c Release --project Entrenamiento -- --prueba-humo       -> smoke test (estado, reanudacion, AUTO-PESOS, latencia)
// Estado, logs e informes: Entrenamiento/resultados/ | rivales historicos: Entrenamiento/rivales/
// =====================================================================================================

Func<IPokerAgent> crearMiAgente = () => new FI();

var rivales = new List<(string Nombre, Func<IPokerAgent> Crear)>
{
    ("jackpot", () => new jackpot()),
    ("Station", () => new CallingStationAgent()),
    ("Raiser", () => new AlwaysRaiseAgent()),
    ("Random", () => new RandomAgent()),
};

Console.OutputEncoding = System.Text.Encoding.UTF8;

if (OpcionesEntrenamiento.EsEntrenamiento(args))
    return Entrenador.Ejecutar(args);

// Prueba rapida: [segundos] (defecto 30) y --final (SDK v0.4.0: la fase B simula la mesa final, solo gana el 1.o).
bool mesaFinal = args.Any(a => a.Equals("--final", StringComparison.OrdinalIgnoreCase));
string argSegundos = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
double segundos = argSegundos != null ? double.Parse(argSegundos, CultureInfo.InvariantCulture) : 30;
Console.WriteLine($"AgentsPoker.Core v{typeof(IPokerAgent).Assembly.GetName().Version.ToString(3)} | Agente: FI | {segundos} s por fase{(mesaFinal ? " | MESA FINAL" : "")}");

// -----------------------------------------------------------------------------------------------------
// FASE A: LARGO PLAZO — bb/100 en modo Training (sin timeout = maxima velocidad)
// -----------------------------------------------------------------------------------------------------
{
    var cfg = GameConfig.Training(seed: 1);
    var mesa = new PokerTable(cfg);
    var yo = new Cronometro(crearMiAgente());
    mesa.Seat(yo, "FI");
    foreach (var r in rivales) mesa.Seat(r.Crear(), r.Nombre);

    long manos = 0;
    double sumaBb = 0, sumaBb2 = 0;
    int errores = 0;
    var reloj = Stopwatch.StartNew();
    while (reloj.Elapsed.TotalSeconds < segundos)
    {
        for (int s = 0; s < mesa.SeatCount; s++)
            if (mesa.GetStack(s) == 0) mesa.SetStack(s, cfg.StartingStack);
        var res = mesa.PlayHand();
        double bb = res.Net[0] / (double)cfg.BigBlind;
        sumaBb += bb;
        sumaBb2 += bb * bb;
        manos++;
        foreach (var e in res.Errors)
            if (e.Seat == 0 && errores++ < 10) Console.WriteLine("  ERROR " + e);
    }
    double media = sumaBb / manos;
    double margen = 1.96 * Math.Sqrt(Math.Max(0, sumaBb2 / manos - media * media) / manos);
    Console.WriteLine($"\nA) Largo plazo: {manos:N0} manos ({manos / reloj.Elapsed.TotalSeconds:N0} manos/s)");
    Console.WriteLine($"   Resultado: {media * 100:+0.0;-0.0} ± {margen * 100:0.0} bb/100");
    Console.WriteLine($"   Decision: {yo.TotalMs / Math.Max(1, yo.Decisiones):F2} ms prom, {yo.MaxMs:F1} ms max   Errores: {errores}");
    if (yo.MaxMs > 300) Console.WriteLine("   ¡Cuidado! La Arena (Unity/Mono) es mas lenta que .NET en tu PC: apunta a < 300 ms max aqui.");
}

// -----------------------------------------------------------------------------------------------------
// FASE B: FORMATO TORNEO — Mesas de 30 manos, stack 10 000, Top 3 clasifica, asientos rotados al azar
// -----------------------------------------------------------------------------------------------------
{
    var rng = new Random(7);
    int mesas = 0, clasifica = 0, gana = 0;
    long rankSuma = 0, stackSuma = 0;
    int clasificanPorMesa = mesaFinal ? MatchInfo.FinalTableQualifyingSpots : Math.Min(3, rivales.Count);
    var reloj = Stopwatch.StartNew();
    while (reloj.Elapsed.TotalSeconds < segundos)
    {
        var asientos = new List<(string Nombre, Func<IPokerAgent> Crear)> { ("FI", crearMiAgente) };
        asientos.AddRange(rivales);
        asientos = asientos.OrderBy(_ => rng.Next()).ToList();

        var mesa = new PokerTable(GameConfig.Training(seed: rng.Next()));
        foreach (var a in asientos) mesa.Seat(a.Crear(), a.Nombre);
        var partida = mesaFinal
            ? new TableMatch(mesa, MatchInfo.Standalone(30, clasificanPorMesa, true, asientos.Count))
            : new TableMatch(mesa, handsToPlay: 30, qualifiers: clasificanPorMesa);
        partida.PlayAll();

        var yo = partida.GetStandings().First(s => s.Name == "FI");
        mesas++;
        if (yo.Qualifies) clasifica++;
        if (yo.Rank == 1) gana++;
        rankSuma += yo.Rank;
        stackSuma += yo.Stack;
    }
    double p = clasifica / (double)mesas;
    Console.WriteLine($"\nB) Formato torneo: {mesas:N0} mesas de 30 manos, {1 + rivales.Count} jugadores, top {clasificanPorMesa} clasifica");
    Console.WriteLine($"   Clasif% {100 * p:F1} ± {100 * 1.96 * Math.Sqrt(p * (1 - p) / mesas):F1}   Gana% {100.0 * gana / mesas:F1}" +
                      $"   Puesto prom {rankSuma / (double)mesas:F2}   Stack prom {stackSuma / mesas:N0}");
}

Console.WriteLine("\nSiguiente paso, con el timeout real del torneo (1000 ms):  .\\run.cmd bench --agent FI --builtin Heuristic*5 --matches 200");
return 0;

/// <summary>Mide el tiempo de cada decision y reenvia OnHandEnd a FI.</summary>
sealed class Cronometro : IPokerAgent, IHandObserver
{
    private readonly IPokerAgent _agente;
    public double MaxMs, TotalMs;
    public long Decisiones;

    public Cronometro(IPokerAgent agente) { _agente = agente; }
    public void Initialize(string agentName) => _agente.Initialize(agentName);

    public ActionType GetAction(PlayerObservation o)
    {
        var sw = Stopwatch.StartNew();
        try { return _agente.GetAction(o); }
        finally
        {
            double ms = sw.Elapsed.TotalMilliseconds;
            TotalMs += ms;
            Decisiones++;
            if (ms > MaxMs) MaxMs = ms;
        }
    }

    public void OnHandEnd(HandSummary s)
    {
        if (_agente is IHandObserver h) h.OnHandEnd(s);
    }
}
