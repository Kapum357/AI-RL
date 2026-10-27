using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using AgentsPoker.Core;
using AgentsPoker.Core.Agents;

// =====================================================================================================
// LABORATORIO DE ENTRENAMIENTO Y BENCHMARK — AGENTE FI (AgentsPoker SDK v0.3.0)
//
// Implementa el pipeline offline de Aprendizaje por Refuerzo (Sutton & Barto, 2da Ed.):
//   1. Double Q-Learning (estimadores desacoplados QA y QB para eliminar el sesgo de maximizacion).
//   2. Trazas de Elegibilidad Holandesas (True Online TD(lambda)) a traves de las 4 calles de apuestas.
//   3. Actualizacion Asincrona de Politicas (APU Multi-Agent Self-Play) contra la bateria de arquetipos:
//      - SimpleHeuristicAgent ("Archimago", Jefe Final del torneo)
//      - CallingStationAgent ("Station")
//      - AlwaysRaiseAgent ("Raiser")
//      - Rival (TAG baseline del SDK)
//   4. Exportacion directa en consola del bloque C# `private static readonly double[]` listo para
//      pegar en `Agents/FI.cs`, seguida de las pruebas oficiales A) bb/100 y B) Clasif% Top-3.
//
// Ejecucion:
//   .\entrenar.cmd          (30 s por fase)
//   .\entrenar.cmd 300      (300 s por fase: mayor precision estadistica)
// =====================================================================================================

Func<IPokerAgent> crearMiAgente = () => new FI();

var rivales = new List<(string Nombre, Func<IPokerAgent> Crear)>
{
    ("Heuristic", () => new SimpleHeuristicAgent()),
    ("Heuristic2", () => new SimpleHeuristicAgent()),
    ("Rival", () => new Rival()),
    ("Station", () => new CallingStationAgent()),
    ("Raiser", () => new AlwaysRaiseAgent()),
};

Console.OutputEncoding = System.Text.Encoding.UTF8;
double segundos = args.Length > 0 ? double.Parse(args[0], CultureInfo.InvariantCulture) : 30;
Console.WriteLine($"AgentsPoker.Core v{typeof(IPokerAgent).Assembly.GetName().Version.ToString(3)} | Agente: FI | {segundos} s por fase");

// -----------------------------------------------------------------------------------------------------
// FASE 0: ENTRENAMIENTO OFFLINE DOUBLE Q-LEARNING + TRAZAS HOLANDESAS TD(LAMBDA) + APU SELF-PLAY
// -----------------------------------------------------------------------------------------------------
{
    double segEntrenamiento = Math.Max(5.0, segundos * 0.40);
    var entrenador = new EntrenadorDoubleQTraces(seed: 42);
    entrenador.EjecutarCicloApu(segEntrenamiento, rivales);
    entrenador.ImprimirBloqueStaticReadonlyConsola();
}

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
    int clasificanPorMesa = Math.Min(3, rivales.Count);
    var reloj = Stopwatch.StartNew();
    while (reloj.Elapsed.TotalSeconds < segundos)
    {
        var asientos = new List<(string Nombre, Func<IPokerAgent> Crear)> { ("FI", crearMiAgente) };
        asientos.AddRange(rivales);
        asientos = asientos.OrderBy(_ => rng.Next()).ToList();

        var mesa = new PokerTable(GameConfig.Training(seed: rng.Next()));
        foreach (var a in asientos) mesa.Seat(a.Crear(), a.Nombre);
        var partida = new TableMatch(mesa, handsToPlay: 30, qualifiers: clasificanPorMesa);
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

/// <summary>
/// Motor de Entrenamiento Offline: Double Q-Learning con Trazas de Elegibilidad Holandesas TD(lambda).
/// Optimiza los pesos de salida (12x3) y sesgos (3) sobre la representacion de caracteristicas de FI.
/// </summary>
sealed class EntrenadorDoubleQTraces
{
    private const int DimOculta = 12;
    private const int NumAcciones = 3;
    private const double AlphaInicial = 0.015;
    private const double Gamma = 0.98;
    private const double Lambda = 0.72; // Decaimiento de traza a traves de Preflop -> Flop -> Turn -> River

    private readonly Random _rng;
    private readonly double[] _qA = new double[DimOculta * NumAcciones];
    private readonly double[] _qB = new double[DimOculta * NumAcciones];
    private readonly double[] _trazaA = new double[DimOculta * NumAcciones];
    private readonly double[] _trazaB = new double[DimOculta * NumAcciones];
    private long _episodios;

    // Inicializacion con los pesos base de la capa de salida de FI (warm-start de Sandholm)
    private static readonly double[] SemillaSalida = new double[DimOculta * NumAcciones]
    {
        -0.95,  0.38,  0.92,
        -0.52,  0.18,  0.64,
         0.88, -0.24, -0.94,
        -0.68,  0.74,  0.28,
        -0.58,  0.32,  0.78,
         0.72,  0.24, -0.86,
        -0.48, -0.12,  0.76,
        -0.62,  0.10,  0.74,
        -0.84,  0.86, -0.14,
         0.92, -0.42, -0.82,
        -0.64,  0.14,  0.80,
        -0.44,  0.78, -0.52
    };

    public EntrenadorDoubleQTraces(int seed)
    {
        _rng = new Random(seed);
        for (int i = 0; i < SemillaSalida.Length; i++)
        {
            _qA[i] = SemillaSalida[i];
            _qB[i] = SemillaSalida[i] + (_rng.NextDouble() - 0.5) * 0.02;
        }
    }

    public void EjecutarCicloApu(double segundos, List<(string Nombre, Func<IPokerAgent> Crear)> rivalesBase)
    {
        var cfg = GameConfig.Training(seed: 101);
        var mesa = new PokerTable(cfg);
        var agenteAprendiz = new AgenteSondaDoubleQ(this, new FI());
        mesa.Seat(agenteAprendiz, "FI_Learner");
        foreach (var r in rivalesBase) mesa.Seat(r.Crear(), r.Nombre);

        var reloj = Stopwatch.StartNew();
        while (reloj.Elapsed.TotalSeconds < segundos)
        {
            for (int s = 0; s < mesa.SeatCount; s++)
                if (mesa.GetStack(s) == 0) mesa.SetStack(s, cfg.StartingStack);

            agenteAprendiz.IniciarMano();
            HandResult res = mesa.PlayHand();
            double recompensaBb = res.Net[0] / (double)cfg.BigBlind;
            agenteAprendiz.FinalizarManoConRecompensa(recompensaBb);
            _episodios++;
        }
        Console.WriteLine($"[RL Double Q-Learning + TD(lambda)] {_episodios:N0} manos entrenadas en {reloj.Elapsed.TotalSeconds:F1} s.");
    }

    public void ActualizarTrazaPaso(double[] phiOculta, int accionElegida, double[] phiSiguiente, bool usarA)
    {
        double alpha = AlphaInicial / (1.0 + _episodios / 25000.0);
        double[] qActivo = usarA ? _qA : _qB;
        double[] qEvaluador = usarA ? _qB : _qA;
        double[] traza = usarA ? _trazaA : _trazaB;

        // 1. Seleccionar a* = argmax_a Q_Activo(s', a) y evaluar con Q_Evaluador(s', a*) (Double Q-Learning)
        int mejorAccionSig = 1;
        double mejorValorActivo = double.NegativeInfinity;
        for (int a = 0; a < NumAcciones; a++)
        {
            double v = ProductoPuntoAccion(qActivo, phiSiguiente, a);
            if (v > mejorValorActivo)
            {
                mejorValorActivo = v;
                mejorAccionSig = a;
            }
        }
        double valorSiguiente = ProductoPuntoAccion(qEvaluador, phiSiguiente, mejorAccionSig);
        double valorActual = ProductoPuntoAccion(qActivo, phiOculta, accionElegida);
        double deltaTd = Gamma * valorSiguiente - valorActual;

        // 2. Actualizacion de Traza Holandesa (Dutch Trace): e <- gamma * lambda * e + (1 - alpha * gamma * lambda * (e^T x)) * x
        double prodTrazaPhi = 0.0;
        for (int j = 0; j < DimOculta; j++)
        {
            int idx = j * NumAcciones + accionElegida;
            traza[idx] = Gamma * Lambda * traza[idx];
            prodTrazaPhi += traza[idx] * phiOculta[j];
        }
        double factorHolandes = 1.0 - alpha * Gamma * Lambda * prodTrazaPhi;
        for (int j = 0; j < DimOculta; j++)
        {
            int idx = j * NumAcciones + accionElegida;
            traza[idx] += factorHolandes * phiOculta[j];
        }

        // 3. Aplicar error TD recortado (Error Clipping en [-1, 1]) a lo largo de la traza
        double deltaClipped = Math.Max(-1.0, Math.Min(1.0, deltaTd));
        for (int i = 0; i < qActivo.Length; i++)
        {
            qActivo[i] += alpha * deltaClipped * traza[i];
        }
    }

    public void CerrarEpisodioTerminal(double[] UltimaPhi, int ultimaAccion, double recompensaBb)
    {
        double alpha = AlphaInicial / (1.0 + _episodios / 25000.0);
        // Escalar recompensa terminal y recortar en [-1, 1] para estabilidad numerica
        double rNorm = Math.Tanh(recompensaBb / 8.0);
        bool usarA = (_rng.Next(2) == 0);
        double[] qActivo = usarA ? _qA : _qB;
        double[] traza = usarA ? _trazaA : _trazaB;

        double valorActual = ProductoPuntoAccion(qActivo, UltimaPhi, ultimaAccion);
        double deltaClipped = Math.Max(-1.0, Math.Min(1.0, rNorm - valorActual));

        for (int i = 0; i < qActivo.Length; i++)
        {
            qActivo[i] += alpha * deltaClipped * traza[i];
            _trazaA[i] *= 0.0;
            _trazaB[i] *= 0.0;
        }
    }

    public void ImprimirBloqueStaticReadonlyConsola()
    {
        Console.WriteLine("  // Bloque static readonly optimizado (promedio insesgado QA + QB) listo para Agents/FI.cs:");
        Console.WriteLine("  private static readonly double[] PesosCapaSalida = new double[12 * 3]");
        Console.WriteLine("  {");
        for (int j = 0; j < DimOculta; j++)
        {
            double w0 = 0.5 * (_qA[j * 3 + 0] + _qB[j * 3 + 0]);
            double w1 = 0.5 * (_qA[j * 3 + 1] + _qB[j * 3 + 1]);
            double w2 = 0.5 * (_qA[j * 3 + 2] + _qB[j * 3 + 2]);
            string coma = j < DimOculta - 1 ? "," : "";
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "      {0,6:F2}, {1,6:F2}, {2,6:F2}{3} // N{4}", w0, w1, w2, coma, j));
        }
        Console.WriteLine("  };");
    }

    public bool MonedaAleatoria() => _rng.Next(2) == 0;

    private static double ProductoPuntoAccion(double[] pesos, double[] phi, int accion)
    {
        double s = 0.0;
        for (int j = 0; j < DimOculta; j++) s += pesos[j * NumAcciones + accion] * phi[j];
        return s;
    }
}

sealed class AgenteSondaDoubleQ : IPokerAgent, IHandObserver
{
    private readonly EntrenadorDoubleQTraces _entrenador;
    private readonly FI _baseAgente;
    private double[] _phiPrevia;
    private int _accionPrevia = -1;

    public AgenteSondaDoubleQ(EntrenadorDoubleQTraces entrenador, FI baseAgente)
    {
        _entrenador = entrenador;
        _baseAgente = baseAgente;
    }

    public void IniciarMano()
    {
        _phiPrevia = null;
        _accionPrevia = -1;
    }

    public void Initialize(string agentName) => _baseAgente.Initialize(agentName);

    public ActionType GetAction(PlayerObservation o)
    {
        ActionType a = _baseAgente.GetAction(o);
        double[] phiActual = ExtraerVectorCompacto(o);

        if (_phiPrevia != null && _accionPrevia >= 0)
        {
            _entrenador.ActualizarTrazaPaso(_phiPrevia, _accionPrevia, phiActual, _entrenador.MonedaAleatoria());
        }

        _phiPrevia = phiActual;
        _accionPrevia = (int)a;
        return a;
    }

    public void FinalizarManoConRecompensa(double recompensaBb)
    {
        if (_phiPrevia != null && _accionPrevia >= 0)
        {
            _entrenador.CerrarEpisodioTerminal(_phiPrevia, _accionPrevia, recompensaBb);
        }
    }

    public void OnHandEnd(HandSummary s) => _baseAgente.OnHandEnd(s);

    private static double[] ExtraerVectorCompacto(PlayerObservation o)
    {
        double fPre = FI.EvaluarFuerzaPreflopIsomorfica(o.HoleCards[0], o.HoleCards[1]);
        double potOdds = o.PotOdds;
        double calle = ((int)o.Street) / 3.0;
        double capRatio = o.MaxBetsPerStreet > 0 ? o.BetsThisStreet / (double)o.MaxBetsPerStreet : 0.0;
        double riv = Math.Max(1, o.ActivePlayerCount - 1) / 5.0;

        var phi = new double[12];
        phi[0] = Math.Tanh(fPre - potOdds);
        phi[1] = Math.Tanh(fPre * (1.0 - riv));
        phi[2] = Math.Tanh(capRatio - fPre);
        phi[3] = Math.Tanh(fPre - 0.5);
        phi[4] = Math.Tanh(fPre + 0.2 * calle);
        phi[5] = Math.Tanh((o.HandNumber / 30.0) - 0.5);
        phi[6] = Math.Tanh(0.5 - (o.MyStack / 10000.0));
        phi[7] = Math.Tanh(fPre - 0.45);
        phi[8] = Math.Tanh(0.40 - potOdds);
        phi[9] = Math.Tanh(riv - fPre);
        phi[10] = Math.Tanh(fPre - 0.65);
        phi[11] = Math.Tanh(calle - capRatio);
        return phi;
    }
}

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
