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
// LABORATORIO DE CO-EVOLUCION Y ENTRENAMIENTO AUTONOMO — FI & JACKPOT (AgentsPoker SDK v0.3.0)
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

if (args.Any(a => a.Equals("--auto", StringComparison.OrdinalIgnoreCase)))
{
    CoEvolutionEngine.Ejecutar(args);
    return;
}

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

public sealed class EstadoLiga
{
    public int Generacion { get; set; }
    public double MinutosTotales { get; set; }
    public int PromocionesFI { get; set; }
    public int PromocionesJackpot { get; set; }
    public double[] CampeonFI { get; set; }
    public double[] CampeonJackpot { get; set; }
    public double[] AdamM_FI { get; set; }
    public double[] AdamV_FI { get; set; }
    public double[] AdamM_Jackpot { get; set; }
    public double[] AdamV_Jackpot { get; set; }
    public List<double[]> HofFI { get; set; } = new List<double[]>();
    public List<double[]> HofJackpot { get; set; } = new List<double[]>();
}

public static class CoEvolutionEngine
{
    private const int SimsFijasFI = 180;
    private const int SimsFijasJackpot = 80;

    public static void Ejecutar(string[] args)
    {
        double duracionMinutos = 480.0;
        double checkpointMin = 60.0;
        bool reanudar = args.Any(a => a.Equals("--reanudar", StringComparison.OrdinalIgnoreCase));

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--horas", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length &&
                double.TryParse(args[i + 1], NumberStyles.Any, CultureInfo.InvariantCulture, out double h))
            {
                duracionMinutos = h * 60.0;
            }
            else if (args[i].Equals("--minutos", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length &&
                     double.TryParse(args[i + 1], NumberStyles.Any, CultureInfo.InvariantCulture, out double m))
            {
                duracionMinutos = m;
            }
            else if (args[i].Equals("--checkpoint-min", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length &&
                     double.TryParse(args[i + 1], NumberStyles.Any, CultureInfo.InvariantCulture, out double c))
            {
                checkpointMin = Math.Max(1.0, c);
            }
        }

        string sdkDir = EncontrarDirectorioSdk();
        string dirAuto = Path.Combine(sdkDir, "entrenamiento-auto");
        string dirHof = Path.Combine(dirAuto, "hof");
        Directory.CreateDirectory(dirAuto);
        Directory.CreateDirectory(dirHof);

        string rutaEstado = Path.Combine(dirAuto, "estado.json");
        string rutaCsv = Path.Combine(dirAuto, "historial.csv");

        EstadoLiga estado = null;
        if (reanudar && File.Exists(rutaEstado))
        {
            try
            {
                string json = File.ReadAllText(rutaEstado);
                estado = JsonSerializer.Deserialize<EstadoLiga>(json);
                Console.WriteLine($"[Reanudado] Generacion {estado.Generacion}, {estado.MinutosTotales:F1} min previos, Promociones: FI={estado.PromocionesFI}, Jackpot={estado.PromocionesJackpot}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Aviso] No se pudo leer estado previo: {ex.Message}. Iniciando de cero.");
            }
        }

        if (estado == null)
        {
            estado = new EstadoLiga
            {
                Generacion = 0,
                MinutosTotales = 0,
                PromocionesFI = 0,
                PromocionesJackpot = 0,
                CampeonFI = (double[])FI.ParametrosBase.Clone(),
                CampeonJackpot = (double[])jackpot.ParametrosBase.Clone(),
                AdamM_FI = new double[FI.TotalParametros],
                AdamV_FI = new double[FI.TotalParametros],
                AdamM_Jackpot = new double[jackpot.ParametrosBase.Length],
                AdamV_Jackpot = new double[jackpot.ParametrosBase.Length]
            };
        }

        if (!File.Exists(rutaCsv))
        {
            File.WriteAllText(rutaCsv, "Generacion,Agente,DeltaGrad,Score,Promovido,RuidoPct,Minutos\n", Encoding.UTF8);
        }

        Console.WriteLine($"=== INICIO CO-EVOLUCION FI & JACKPOT ===");
        Console.WriteLine($"Meta: {duracionMinutos:F0} min | Checkpoint: cada {checkpointMin:F0} min | Reparto: 90% FI / 10% Jackpot | Ruido: 1-9%");
        Console.WriteLine($"Hilos CPU: {Environment.ProcessorCount} | Dimension FI: {estado.CampeonFI.Length} | Dimension Jackpot: {estado.CampeonJackpot.Length}\n");

        var relojTotal = Stopwatch.StartNew();
        var relojUltimoCheckpoint = Stopwatch.StartNew();
        var rngGlobal = new Random(1337 + estado.Generacion);

        double[] thetaFI = (double[])estado.CampeonFI.Clone();
        double[] thetaJP = (double[])estado.CampeonJackpot.Clone();

        int pasoAdamFI = Math.Max(1, estado.Generacion);
        int pasoAdamJP = Math.Max(1, estado.Generacion / 10);

        while (relojTotal.Elapsed.TotalMinutes < duracionMinutos)
        {
            estado.Generacion++;
            bool optimizarFI = (estado.Generacion % 10) != 0; // 90% FI, 10% Jackpot

            // Ruido dinamico aleatorio entre 1% y 9%
            double ruidoPct = 0.01 + rngGlobal.NextDouble() * 0.08;

            if (optimizarFI)
            {
                pasoAdamFI++;
                double deltaNorm = OptimizarPasoES(
                    thetaFI,
                    estado.AdamM_FI,
                    estado.AdamV_FI,
                    pasoAdamFI,
                    sigma: 0.035,
                    alpha: 0.02,
                    lambdaL2: 0.001,
                    baseOriginal: FI.ParametrosBase,
                    esFI: true,
                    estado,
                    ruidoPct,
                    rngGlobal);

                // Gate de promocion held-out cada 10 generaciones de FI
                if (estado.Generacion % 10 == 9)
                {
                    bool promovido = EvaluarGateHeldOut(thetaFI, estado.CampeonFI, esFI: true, estado, rngGlobal, out double edge);
                    if (promovido)
                    {
                        estado.PromocionesFI++;
                        estado.HofFI.Add((double[])estado.CampeonFI.Clone());
                        if (estado.HofFI.Count > 15) estado.HofFI.RemoveAt(0);
                        estado.CampeonFI = (double[])thetaFI.Clone();

                        ActualizarCodigoFI(sdkDir, estado.CampeonFI);
                        Console.WriteLine($"\n>>> [PROMOCION FI] Gen {estado.Generacion}: Ventaja held-out +{edge:F3} sobre campeon. FI.cs actualizado!");
                    }
                }

                if (estado.Generacion % 5 == 0 || relojUltimoCheckpoint.Elapsed.TotalMinutes >= checkpointMin)
                {
                    double mins = estado.MinutosTotales + relojTotal.Elapsed.TotalMinutes;
                    Console.WriteLine($"[Gen {estado.Generacion,4} | FI] Delta: {deltaNorm:F3} | Ruido: {ruidoPct * 100:F1}% | Promociones FI: {estado.PromocionesFI}, JP: {estado.PromocionesJackpot} | {mins:F1}m");
                }
            }
            else
            {
                pasoAdamJP++;
                double deltaNorm = OptimizarPasoES(
                    thetaJP,
                    estado.AdamM_Jackpot,
                    estado.AdamV_Jackpot,
                    pasoAdamJP,
                    sigma: 0.03,
                    alpha: 0.015,
                    lambdaL2: 0.001,
                    baseOriginal: jackpot.ParametrosBase,
                    esFI: false,
                    estado,
                    ruidoPct,
                    rngGlobal);

                // Gate de promocion held-out para Jackpot
                bool promovido = EvaluarGateHeldOut(thetaJP, estado.CampeonJackpot, esFI: false, estado, rngGlobal, out double edge);
                if (promovido)
                {
                    estado.PromocionesJackpot++;
                    estado.HofJackpot.Add((double[])estado.CampeonJackpot.Clone());
                    if (estado.HofJackpot.Count > 15) estado.HofJackpot.RemoveAt(0);
                    estado.CampeonJackpot = (double[])thetaJP.Clone();

                    ActualizarCodigoJackpot(sdkDir, estado.CampeonJackpot);
                    Console.WriteLine($"\n>>> [PROMOCION JACKPOT] Gen {estado.Generacion}: Ventaja held-out +{edge:F3}. jackpot.cs actualizado!");
                }

                double mins = estado.MinutosTotales + relojTotal.Elapsed.TotalMinutes;
                Console.WriteLine($"[Gen {estado.Generacion,4} | JP] Delta: {deltaNorm:F3} | Ruido: {ruidoPct * 100:F1}% | Promociones FI: {estado.PromocionesFI}, JP: {estado.PromocionesJackpot} | {mins:F1}m");
            }

            // Checkpoint horario a disco
            if (relojUltimoCheckpoint.Elapsed.TotalMinutes >= checkpointMin)
            {
                estado.MinutosTotales += relojUltimoCheckpoint.Elapsed.TotalMinutes;
                relojUltimoCheckpoint.Restart();
                GuardarEstado(rutaEstado, estado);
                ActualizarCodigoFI(sdkDir, estado.CampeonFI);
                ActualizarCodigoJackpot(sdkDir, estado.CampeonJackpot);
                Console.WriteLine($"[Checkpoint Guardado] {estado.MinutosTotales:F1} min acumulados.");
            }
        }

        // Cierre final
        estado.MinutosTotales += relojUltimoCheckpoint.Elapsed.TotalMinutes;
        GuardarEstado(rutaEstado, estado);
        ActualizarCodigoFI(sdkDir, estado.CampeonFI);
        ActualizarCodigoJackpot(sdkDir, estado.CampeonJackpot);

        Console.WriteLine($"\n=== CO-EVOLUCION COMPLETADA ===");
        Console.WriteLine($"Total Generaciones: {estado.Generacion} | Minutos: {estado.MinutosTotales:F1}");
        Console.WriteLine($"Promociones FI: {estado.PromocionesFI} | Promociones Jackpot: {estado.PromocionesJackpot}");
        Console.WriteLine($"Archivos actualizados: FI/Agents/FI.cs y FI/Agents/jackpot.cs");
    }

    private static double OptimizarPasoES(
        double[] theta,
        double[] adamM,
        double[] adamV,
        int t,
        double sigma,
        double alpha,
        double lambdaL2,
        double[] baseOriginal,
        bool esFI,
        EstadoLiga estado,
        double ruidoPct,
        Random rng)
    {
        int dim = theta.Length;
        int numPares = 8;
        int partidasPorEvaluacion = 12;

        var epsilons = new double[numPares][];
        for (int p = 0; p < numPares; p++)
        {
            var ep = new double[dim];
            for (int d = 0; d < dim; d++) ep[d] = Normal(rng);
            epsilons[p] = ep;
        }

        int semillaBase = rng.Next();
        var scoresPos = new double[numPares];
        var scoresNeg = new double[numPares];

        Parallel.For(0, numPares, p =>
        {
            var rngP = new Random(semillaBase + p * 31);
            var ep = epsilons[p];

            var thetaPos = new double[dim];
            var thetaNeg = new double[dim];
            for (int d = 0; d < dim; d++)
            {
                thetaPos[d] = theta[d] + sigma * ep[d];
                thetaNeg[d] = theta[d] - sigma * ep[d];
            }

            scoresPos[p] = EvaluarCandidato(thetaPos, esFI, estado, partidasPorEvaluacion, ruidoPct, rngP.Next());
            scoresNeg[p] = EvaluarCandidato(thetaNeg, esFI, estado, partidasPorEvaluacion, ruidoPct, rngP.Next());
        });

        double b1 = 0.9;
        double b2 = 0.999;
        double epsAdam = 1e-8;
        double gradNorm = 0.0;

        for (int d = 0; d < dim; d++)
        {
            double suma = 0.0;
            for (int p = 0; p < numPares; p++)
            {
                suma += (scoresPos[p] - scoresNeg[p]) * epsilons[p][d];
            }
            double grad = suma / (2.0 * numPares * sigma);

            grad -= lambdaL2 * (theta[d] - baseOriginal[d]);

            adamM[d] = b1 * adamM[d] + (1.0 - b1) * grad;
            adamV[d] = b2 * adamV[d] + (1.0 - b2) * grad * grad;

            double mHat = adamM[d] / (1.0 - Math.Pow(b1, t));
            double vHat = adamV[d] / (1.0 - Math.Pow(b2, t));

            double paso = alpha * mHat / (Math.Sqrt(vHat) + epsAdam);
            theta[d] += paso;
            gradNorm += paso * paso;
        }

        return Math.Sqrt(gradNorm);
    }

    private static double EvaluarCandidato(double[] parametros, bool esFI, EstadoLiga estado, int matches, double ruidoPct, int seed)
    {
        var rng = new Random(seed);
        double scoreAcumulado = 0.0;

        for (int m = 0; m < matches; m++)
        {
            int numJugadores = rng.Next(3, 7);
            int clasifican = Math.Min(3, numJugadores - 1);

            var mesa = new PokerTable(GameConfig.Training(seed: rng.Next()));
            IPokerAgent cand = esFI ? (IPokerAgent)new FI(parametros, SimsFijasFI) : new jackpot(parametros, SimsFijasJackpot);

            var asientos = new List<(string Nombre, IPokerAgent Agente)>
            {
                ("CANDIDATO", cand)
            };

            for (int s = 1; s < numJugadores; s++)
            {
                if (rng.NextDouble() < ruidoPct)
                {
                    asientos.Add(($"Random_{s}", new RandomAgent()));
                }
                else if (esFI)
                {
                    double r = rng.NextDouble();
                    if (r < 0.40)
                    {
                        asientos.Add(($"JP_{s}", new jackpot(estado.CampeonJackpot, SimsFijasJackpot)));
                    }
                    else if (r < 0.65 && estado.HofJackpot.Count > 0)
                    {
                        var pJp = estado.HofJackpot[rng.Next(estado.HofJackpot.Count)];
                        asientos.Add(($"JpHof_{s}", new jackpot(pJp, SimsFijasJackpot)));
                    }
                    else if (r < 0.85)
                    {
                        asientos.Add(($"FI_Champ_{s}", new FI(estado.CampeonFI, SimsFijasFI)));
                    }
                    else if (estado.HofFI.Count > 0)
                    {
                        var pFi = estado.HofFI[rng.Next(estado.HofFI.Count)];
                        asientos.Add(($"FiHof_{s}", new FI(pFi, SimsFijasFI)));
                    }
                    else
                    {
                        asientos.Add(($"JP_Sub_{s}", new jackpot(estado.CampeonJackpot, SimsFijasJackpot)));
                    }
                }
                else
                {
                    double r = rng.NextDouble();
                    if (r < 0.55)
                    {
                        asientos.Add(($"FI_{s}", new FI(estado.CampeonFI, SimsFijasFI)));
                    }
                    else if (r < 0.75 && estado.HofFI.Count > 0)
                    {
                        var pFi = estado.HofFI[rng.Next(estado.HofFI.Count)];
                        asientos.Add(($"FiHof_{s}", new FI(pFi, SimsFijasFI)));
                    }
                    else if (r < 0.90)
                    {
                        asientos.Add(($"JP_Champ_{s}", new jackpot(estado.CampeonJackpot, SimsFijasJackpot)));
                    }
                    else if (estado.HofJackpot.Count > 0)
                    {
                        var pJp = estado.HofJackpot[rng.Next(estado.HofJackpot.Count)];
                        asientos.Add(($"JpHof_{s}", new jackpot(pJp, SimsFijasJackpot)));
                    }
                    else
                    {
                        asientos.Add(($"FI_Sub_{s}", new FI(estado.CampeonFI, SimsFijasFI)));
                    }
                }
            }

            for (int i = asientos.Count - 1; i > 0; i--)
            {
                int k = rng.Next(i + 1);
                var tmp = asientos[i];
                asientos[i] = asientos[k];
                asientos[k] = tmp;
            }

            foreach (var a in asientos) mesa.Seat(a.Agente, a.Nombre);

            var partida = new TableMatch(mesa, handsToPlay: 30, qualifiers: clasifican);
            partida.PlayAll();

            var candStanding = partida.GetStandings().First(st => st.Name == "CANDIDATO");

            double qualScore = candStanding.Qualifies ? 1.0 : 0.0;
            double rankScore = (numJugadores - candStanding.Rank) / (double)(numJugadores - 1);
            double chipDelta = Math.Max(-1.0, Math.Min(1.0, (candStanding.Stack - 10000) / 10000.0));

            scoreAcumulado += 0.50 * qualScore + 0.30 * rankScore + 0.20 * chipDelta;
        }

        return scoreAcumulado / matches;
    }

    private static bool EvaluarGateHeldOut(double[] candidato, double[] campeon, bool esFI, EstadoLiga estado, Random rng, out double edge)
    {
        int mesasPrueba = 40;
        int seedHeldOut = rng.Next();
        var diffs = new double[mesasPrueba];

        Parallel.For(0, mesasPrueba, m =>
        {
            var rngM = new Random(seedHeldOut + m * 79);
            int nPlayers = rngM.Next(4, 7);
            int qualifiers = Math.Min(3, nPlayers - 1);

            IPokerAgent agCand = esFI ? (IPokerAgent)new FI(candidato, SimsFijasFI) : new jackpot(candidato, SimsFijasJackpot);
            IPokerAgent agChamp = esFI ? (IPokerAgent)new FI(campeon, SimsFijasFI) : new jackpot(campeon, SimsFijasJackpot);

            var mesa = new PokerTable(GameConfig.Training(seed: rngM.Next()));
            var asientos = new List<(string Nombre, IPokerAgent Agente)>
            {
                ("CAND", agCand),
                ("CHAMP", agChamp)
            };

            for (int s = 2; s < nPlayers; s++)
            {
                if (rngM.NextDouble() < 0.06)
                {
                    asientos.Add(($"Random_{s}", new RandomAgent()));
                }
                else if (esFI)
                {
                    asientos.Add(($"JP_{s}", new jackpot(estado.CampeonJackpot, SimsFijasJackpot)));
                }
                else
                {
                    asientos.Add(($"FI_{s}", new FI(estado.CampeonFI, SimsFijasFI)));
                }
            }

            for (int i = asientos.Count - 1; i > 0; i--)
            {
                int k = rngM.Next(i + 1);
                var tmp = asientos[i];
                asientos[i] = asientos[k];
                asientos[k] = tmp;
            }

            foreach (var a in asientos) mesa.Seat(a.Agente, a.Nombre);
            var match = new TableMatch(mesa, handsToPlay: 30, qualifiers: qualifiers);
            match.PlayAll();

            var stCand = match.GetStandings().First(s => s.Name == "CAND");
            var stChamp = match.GetStandings().First(s => s.Name == "CHAMP");

            double sCand = (stCand.Qualifies ? 1.0 : 0.0) + (nPlayers - stCand.Rank) / (double)nPlayers;
            double sChamp = (stChamp.Qualifies ? 1.0 : 0.0) + (nPlayers - stChamp.Rank) / (double)nPlayers;

            diffs[m] = sCand - sChamp;
        });

        double meanEdge = diffs.Average();
        double variance = 0.0;
        for (int i = 0; i < mesasPrueba; i++)
        {
            double delta = diffs[i] - meanEdge;
            variance += delta * delta;
        }
        variance /= (mesasPrueba - 1);
        double stdError = Math.Sqrt(variance / mesasPrueba);

        edge = meanEdge;
        bool pasaGate = edge > 0.012 && (stdError < 0.001 || (edge / stdError) >= 1.28);
        return pasaGate;
    }

    private static void GuardarEstado(string ruta, EstadoLiga estado)
    {
        string tmp = ruta + ".tmp";
        string json = JsonSerializer.Serialize(estado, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(tmp, json, Encoding.UTF8);
        File.Copy(tmp, ruta, overwrite: true);
        File.Delete(tmp);
    }

    public static void ActualizarCodigoFI(string sdkDir, double[] pesos)
    {
        string ruta = Path.Combine(sdkDir, "Agents", "FI.cs");
        if (!File.Exists(ruta)) return;
        string texto = File.ReadAllText(ruta);

        int inicio = texto.IndexOf("// <AUTO-PESOS>", StringComparison.Ordinal);
        int fin = texto.IndexOf("// </AUTO-PESOS>", StringComparison.Ordinal);
        if (inicio < 0 || fin < 0 || fin <= inicio) return;

        var sb = new StringBuilder();
        sb.AppendLine("// <AUTO-PESOS>");
        sb.AppendLine("    // Region autogenerada por el laboratorio de entrenamiento. No editar a mano.");
        sb.AppendLine($"    internal static readonly double[] ParametrosBase = new double[{pesos.Length}]");
        sb.AppendLine("    {");

        for (int i = 0; i < pesos.Length; i++)
        {
            if (i % 12 == 0) sb.Append("        ");
            sb.Append(pesos[i].ToString("F4", CultureInfo.InvariantCulture));
            if (i < pesos.Length - 1) sb.Append(", ");
            if (i % 12 == 11 || i == pesos.Length - 1) sb.AppendLine();
        }

        sb.AppendLine("    };");
        sb.Append("    // </AUTO-PESOS>");

        string nuevoTexto = texto.Substring(0, inicio) + sb.ToString() + texto.Substring(fin + "// </AUTO-PESOS>".Length);
        File.WriteAllText(ruta, nuevoTexto, Encoding.UTF8);
    }

    public static void ActualizarCodigoJackpot(string sdkDir, double[] parametros)
    {
        string ruta = Path.Combine(sdkDir, "Agents", "jackpot.cs");
        if (!File.Exists(ruta)) return;
        string texto = File.ReadAllText(ruta);

        int inicio = texto.IndexOf("// <AUTO-PARAMS>", StringComparison.Ordinal);
        int fin = texto.IndexOf("// </AUTO-PARAMS>", StringComparison.Ordinal);
        if (inicio < 0 || fin < 0 || fin <= inicio) return;

        var sb = new StringBuilder();
        sb.AppendLine("// <AUTO-PARAMS>");
        sb.AppendLine("    // Region autogenerada por el laboratorio de entrenamiento. No editar a mano.");
        sb.AppendLine($"    internal static readonly double[] ParametrosBase = new double[{parametros.Length}]");
        sb.AppendLine("    {");

        for (int i = 0; i < parametros.Length; i++)
        {
            if (i % 6 == 0) sb.Append("        ");
            sb.Append(parametros[i].ToString("F4", CultureInfo.InvariantCulture));
            if (i < parametros.Length - 1) sb.Append(", ");
            if (i % 6 == 5 || i == parametros.Length - 1) sb.AppendLine();
        }

        sb.AppendLine("    };");
        sb.Append("    // </AUTO-PARAMS>");

        string nuevoTexto = texto.Substring(0, inicio) + sb.ToString() + texto.Substring(fin + "// </AUTO-PARAMS>".Length);
        File.WriteAllText(ruta, nuevoTexto, Encoding.UTF8);
    }

    private static string EncontrarDirectorioSdk()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 6; i++)
        {
            if (File.Exists(Path.Combine(dir, "Agents", "FI.cs"))) return dir;
            if (File.Exists(Path.Combine(dir, "Fi", "Agents", "FI.cs"))) return Path.Combine(dir, "Fi");
            if (File.Exists(Path.Combine(dir, "FI", "Agents", "FI.cs"))) return Path.Combine(dir, "FI");
            string parent = Path.GetDirectoryName(dir);
            if (string.IsNullOrEmpty(parent) || parent == dir) break;
            dir = parent;
        }
        return Directory.GetCurrentDirectory();
    }

    private static double Normal(Random rng)
    {
        double u1 = 1.0 - rng.NextDouble();
        double u2 = 1.0 - rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}
