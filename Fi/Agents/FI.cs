using System;
using System.Collections.Generic;
using System.Diagnostics;
using AgentsPoker.Core;

/// <summary>
/// FI — Agente autonomo hibrido para Limit Texas Hold'em 6-Max (AgentsPoker SDK v0.3.0).
/// Arquitectura DDD autocontenida en un unico archivo C# 9 / .NET Standard 2.1:
///   1. Blueprint Preflop Isomorfico (169 clases de equivalencia, cero open-limp, Concepto de Brecha).
///   2. Estado de Creencia Bayesiano (Belief State) en 30 manos via IHandObserver.OnHandEnd.
///   3. Motor Monte Carlo ponderado por rangos + Busqueda de Quietud (Quiescence Search, Russell & Norvig)
///      + Equidad Backdoor (4.2%) y Realizacion de Equidad Posicional (IP vs OOP).
///   4. Red Neuronal de Valor (MLP 16->12->3) con pesos static readonly entrenados offline via
///      Double Q-Learning y Trazas de Elegibilidad Holandesas TD(lambda) (Sutton & Barto) + Self-Play APU.
///   5. Controlador de Supervivencia Top-3 (ICM de 30 manos y proteccion de desempate StackHistory).
/// </summary>
public sealed class FI : IPokerAgent, IHandObserver
{
    // Presupuesto estricto bajo reloj: corte suave en 180 ms y corte duro en 220 ms (meta < 300 ms en bench, limite 1000 ms en Arena Unity/Mono).
    private const int PresupuestoSimulacionMs = 175;
    private const int PresupuestoMaximoMs = 220;
    private const int MaxSimulaciones = 14000;
    private const int MinSimulaciones = 280;
    private const int IntentosRechazo = 6;
    // Apuestas por fold equity: descuento de confianza sobre la tasa de fold estimada y margen minimo en ciegas grandes.
    private const double FactorConfianzaFold = 0.90;
    private const double MargenFoldEquityBb = 0.25;
    private const int MinMuestrasFold = 3;
    private const bool FarolEnRiver = true;

    // Los umbrales de apertura, 3-bet, call y raise viven en ParametrosBase (region AUTO-PESOS).
    private const int ManoInicioRectaFinal = 16;    // desde que mano se activa el control de supervivencia Top-3

    // Instancia propia de generador pseudoaleatorio (sin estado compartido entre instancias).
    private readonly Random _rng = new Random(20261016);
    private string _miNombre = "FI";

    // Mapa de perfiles de oponentes indexado por PlayerNames[seat] (invariante a rotaciones de asiento).
    private readonly Dictionary<string, PerfilRival> _perfiles = new Dictionary<string, PerfilRival>(StringComparer.Ordinal);

    // Buffers preasignados por instancia para evitar recoleccion de basura (GC pressure) en el bucle de Monte Carlo.
    private readonly bool[] _cartasUsadas = new bool[Card.DeckSize];
    private readonly int[] _mazoDisponible = new int[Card.DeckSize];
    private readonly Card[] _boardSimulado = new Card[5];
    private readonly LecturaRival[] _lecturasActivos = new LecturaRival[10];
    private int _numLecturas;


    // Buffers preasignados para inferencia MLP (cero allocs en heap por decision)
    private readonly double[] _mlpX = new double[16];
    private readonly double[] _mlpH = new double[12];
    private readonly double[] _mlpY = new double[3];

    // Constantes de offset dentro del vector plano de parametros
    internal const int OffsetPreflop = 0;       // 169 clases preflop (13x13)
    internal const int OffsetW1 = 169;          // 192 pesos capa oculta (16x12)
    internal const int OffsetB1 = 361;          // 12 sesgos capa oculta
    internal const int OffsetW2 = 373;          // 36 pesos capa salida (12x3)
    internal const int OffsetB2 = 409;          // 3 sesgos capa salida
    internal const int OffsetEscalares = 412;   // 15 umbrales tacticos
    internal const int TotalParametros = 427;

    // Vector de parametros de esta instancia y presupuesto fijo de simulaciones (0 = reloj estandar)
    private readonly double[] _p;
    private readonly int _simulacionesFijas;

    public FI() : this(ParametrosBase, 0) { }

    internal FI(double[] parametros, int simulacionesFijas = 0)
    {
        _p = parametros ?? ParametrosBase;
        _simulacionesFijas = simulacionesFijas;
    }

    // <AUTO-PESOS>
    // Region autogenerada por el laboratorio de entrenamiento. No editar a mano.
    internal static readonly double[] ParametrosBase = new double[427]
    {
        -1.4305, 0.4480, -0.4669, 1.2934, 0.2469, 0.3611, 0.5782, -1.2634, -1.3994, -0.6003, 0.0000, 1.0193, 
        3.7095, -0.7097, 3.7436, -0.0581, 0.9618, -0.8890, 0.8869, 0.0876, -0.5747, 0.0038, -1.4400, 0.3771, 
        1.0227, 1.1041, -0.2015, -0.1895, -0.2691, 1.7113, 0.5816, -0.7508, 1.3193, 0.4690, 0.1836, 1.0879, 
        1.2879, 1.0543, 0.6361, 0.6032, -0.1869, 1.6116, -1.3364, -0.2077, 0.7715, -1.4880, 0.6980, -0.3273, 
        0.4967, -0.6241, -0.1315, 2.1252, -0.3369, -0.2498, -0.3828, 2.0330, 2.4818, -0.1509, 0.3740, 0.0016, 
        -0.6096, -0.1014, -1.5039, 2.1807, -0.7557, 0.6976, 0.6321, 0.8634, -0.2596, 0.0837, -0.0942, 0.5076, 
        0.8219, 1.4425, 1.1289, 0.2105, 1.0497, -0.6638, 1.1057, -0.3396, -0.4069, 2.3633, -0.9760, -0.2465, 
        1.2611, -0.1086, 0.3657, -0.3648, 2.0145, -0.6149, 2.4976, 0.8265, 0.2157, 0.5072, 0.0167, 0.7075, 
        -0.8590, 0.0775, -0.1110, -0.4957, 0.0642, 0.4729, 0.8473, 0.9165, 1.2626, 0.1284, 1.0042, -0.5195, 
        1.0772, 1.0433, -0.7027, 2.2356, 1.4446, 1.0583, 1.0688, -0.2773, -1.7652, 0.9679, 0.6473, 1.2737, 
        1.0760, 1.9512, -0.1523, -0.1403, 0.4391, 1.2461, 0.4621, -0.7403, -0.0100, 3.6160, -1.3976, 0.3565, 
        1.2172, 2.0500, 0.5554, -0.1033, 0.0791, -0.2748, -1.3820, 0.2063, 1.7380, 0.3994, 0.9118, 1.0068, 
        0.8256, 0.1520, 0.8762, 0.6303, 0.5150, 1.3076, 0.9172, 2.1268, -0.5828, 2.6236, 1.6834, 1.2145, 
        1.3364, -0.1165, -0.5676, 1.9213, 0.0661, 0.5679, 1.1748, 1.1835, 0.6099, 1.1955, 0.4938, 1.1522, 
        1.3829, 1.3625, -1.1716, 2.5714, -0.5518, 1.1153, -0.3227, -0.7716, -2.1361, -0.9264, 1.4635, -0.0102, 
        -0.1018, -0.7668, 0.0740, -1.1651, 0.4961, 0.1726, -1.1050, 0.7037, -1.5179, 0.0062, 0.2438, 1.4831, 
        -1.6921, -2.0270, -2.4382, 0.1984, 0.6842, -0.9573, -0.8888, 0.4535, 0.9725, -2.5913, -0.0182, -0.9046, 
        0.9584, 1.2417, -0.4481, 0.4583, 0.6529, -2.3951, 1.3288, 0.4046, -0.6488, 1.2407, -0.9388, 0.4746, 
        -1.2424, 1.3882, 0.0347, 0.5874, -0.1322, 1.3958, -1.5266, 0.1872, 0.1542, -0.2343, 2.4572, -2.7415, 
        0.9840, 0.6865, -2.0127, -0.1903, 1.0301, 0.5353, 0.4598, 0.8035, 0.4067, 0.6336, 1.6529, 0.1892, 
        -0.9610, 0.5922, -0.2263, -1.8554, 0.5746, -1.4504, -1.3060, 1.3163, -0.7180, -0.5061, 0.3886, -0.6935, 
        -0.3198, 0.0346, 0.3821, 0.1682, -0.2083, -1.2068, 1.2898, -0.2016, 0.6668, 0.9256, 1.4318, 1.3551, 
        0.5344, 0.8694, 0.3044, -0.5751, -0.1980, -0.9547, -0.5265, 2.2532, -0.8198, -1.2250, -1.4985, 0.7698, 
        0.1960, -1.5353, 0.7054, 0.9121, 2.2718, -0.3583, 0.1922, -0.8275, -1.3469, -0.7125, -0.3630, 0.7314, 
        -0.5860, -0.9753, 0.0456, -0.6624, 0.2598, 2.3514, 1.0659, -0.5318, 0.7754, 0.2952, -1.7471, 0.5836, 
        -1.1697, -0.4519, 1.1776, 0.1168, -0.9818, -0.7960, -1.1165, -0.6425, 0.5335, 0.5253, 0.2991, -0.2894, 
        1.1358, -2.1010, 0.9930, -1.7983, -0.2887, 0.8458, 1.5533, -1.0592, 0.6578, -1.5945, 1.0221, -0.9459, 
        -1.5372, 0.7100, 0.2133, 0.5699, -0.9687, 0.6606, -1.1591, 1.3342, 0.3457, 0.3386, 0.5916, 2.1580, 
        -0.6843, -0.7649, 0.8516, -0.0292, -0.1437, 0.3119, 0.5225, -0.7487, 0.4070, 0.1842, 1.2419, 0.6296, 
        2.4410, 1.8355, -1.3150, -0.6324, -0.4796, -0.2943, 1.5849, 0.7108, -1.9778, 0.3836, 0.5199, -0.0816, 
        0.7851, 0.6472, -0.5840, 1.3356, -1.0074, 0.7341, -0.2782, 0.1039, -0.8123, 1.3143, -0.6620, 0.3174, 
        -0.2798, -1.4263, -0.5819, -0.1273, -0.6037, -2.5631, 1.1013, 0.8699, -0.4647, -0.3409, -0.6019, 0.1649, 
        0.5617, -0.3337, 0.4976, 2.2160, -0.0425, 2.4784, -0.2076, 0.9802, -0.2697, 1.9372, -1.6095, 1.6262, 
        -0.2850, -0.8076, 0.7531, -0.2646, 0.8209, 0.7712, 0.4522, -1.1821, -0.5077, 0.2825, 0.6082, -0.6559, 
        -0.2172, 0.9780, 1.6708, -0.1677, 1.0105, 0.4708, 1.4868, 0.5273, -0.8418, -0.2683, 0.6650, -0.1783, 
        0.0330, 0.1694, -0.0030, 2.3398, 1.4236, -0.5319, 0.4979
    };
    // </AUTO-PESOS>

    // Percentil de cada clase de la matriz base (rango fijo del modelo de rivales; no depende del candidato).
    // Declarado despues de ParametrosBase (los inicializadores static se ejecutan en orden textual).
    private static readonly double[] PercentilPreflop169 = CalcularPercentilesPreflop();


    /// <summary>
    /// Entidad de Dominio: Estado de Creencia Bayesiano (Belief State) de un oponente.
    /// Emplea suavizado de Laplace/Dirichlet para converger dentro de la ventana corta de 30 manos por mesa.
    /// </summary>
    private sealed class PerfilRival
    {
        public int ManosObservadas;
        public int VpipConteo;
        public int AccionesTotales;
        public int ApuestasSubidas;
        public int FoldsObservados;

        // Contadores del modelo de rangos ("Playing the Player", Paterson & Sanders 2025):
        public int PfrConteo;                // manos en que subio preflop (excluye ciegas)
        public int EnfrentoApuestaPostflop;  // veces que actuo postflop teniendo una apuesta por pagar
        public int FoldAnteApuestaPostflop;  // ... y se retiro
        public int ShowdownsTrasAgresion;    // showdowns tras haber apostado/subido postflop
        public int FuerteTrasAgresion;       // ... mostrando doble pareja o mejor
        public int FarolTrasAgresion;        // ... mostrando carta alta (farol)

        // Priors bayesianos calibrados al equilibrio medio de 6-Max Limit Hold'em:
        // VPIP base = 28%, Agresion base = 32%, FoldRate base = 38%.
        public double Vpip => (VpipConteo + 1.68) / (ManosObservadas + 6.0);
        public double Agresion => (ApuestasSubidas + 2.56) / (AccionesTotales + 8.0);
        public double TasaFold => (FoldsObservados + 2.28) / (AccionesTotales + 6.0);

        // PFR base = 15%, Fold ante apuesta postflop base = 40%.
        public double Pfr => (PfrConteo + 0.9) / (ManosObservadas + 6.0);
        public double FoldAnteApuesta => (FoldAnteApuestaPostflop + 1.6) / (EnfrentoApuestaPostflop + 4.0);
        // Honestidad: probabilidad de que su agresion postflop sea doble pareja o mejor (prior 50%).
        public double Honestidad => (FuerteTrasAgresion + 1.0) / (ShowdownsTrasAgresion + 2.0);
        // Tasa de farol observada en showdown (prior 15%).
        public double TasaFarol => (FarolTrasAgresion + 0.45) / (ShowdownsTrasAgresion + 3.0);
        public bool EsCallingStation => EnfrentoApuestaPostflop >= 4 && FoldAnteApuesta < 0.18 && Agresion < 0.25;
    }

    /// <summary>
    /// Value Object: lectura de un rival activo en la mano actual (perfil + acciones de esta mano).
    /// Alimenta el muestreo ponderado del Monte Carlo ("Chance I'm Beat" condicionado a sus acciones).
    /// </summary>
    private struct LecturaRival
    {
        public double Vpip;
        public double Pfr;
        public double Agresion;
        public double Honestidad;
        public double TasaFarol;
        public double FoldAnteApuesta;
        public bool EsStation;
        public int MuestrasFold;
        public bool PusoFichasPreflop;
        public bool SubioPreflop;
        public int AgresionesPostflop;
        public int PagosPostflop;
    }

    /// <summary>
    /// Value Object: Contexto tactico y de supervivencia Top-3 en la mesa actual.
    /// </summary>
    private struct ContextoTorneo
    {
        public int RivalesActivos;
        public int JugadoresConFichas;
        public int MiPuestoActual;
        public int CuposClasificacion;
        public double MargenSobreBurbujaBb;
        public double PresionBurbuja;
        public double ProgresoMesa;
        public bool EnZonaSeguraFinal;
        public bool NecesitaRemontar;
        public bool EstoyEnPosicion;
        public double PosicionNorm;
    }

    public void Initialize(string agentName)
    {
        if (!string.IsNullOrEmpty(agentName))
        {
            _miNombre = agentName;
        }
        _perfiles.Clear();
    }

    public ActionType GetAction(PlayerObservation o)
    {
        var reloj = Stopwatch.StartNew();
        try
        {
            if (o == null || o.HoleCards == null || o.HoleCards.Count < 2)
            {
                return ActionType.CALL;
            }

            ContextoTorneo ctx = AnalizarContextoTorneo(o);
            double fuerzaPreflop = EvaluarFuerzaPreflop(o.HoleCards[0], o.HoleCards[1]);

            // 1. Evaluar perfil del ultimo agresor y la tendencia global de los rivales activos en la mano
            ObtenerMetricasMesaActiva(o, out double vpipAgresor, out double agresionAgresor, out double foldRateMesa, out int cantidadActivos);

            // 2. Rama especializada Preflop (combina Blueprint 6-Max + Belief State + Monte Carlo rapido)
            if (o.Street == Street.Preflop || o.Board == null || o.Board.Count == 0)
            {
                return DecidirPreflop(o, ctx, fuerzaPreflop, vpipAgresor, agresionAgresor, foldRateMesa, reloj);
            }

            // 3. Rama Postflop: Estimacion de Equidad Ponderada por el Belief State + Proyectos Backdoor
            double potencialDraws = EvaluarPotencialProyectosYBackdoor(o.HoleCards[0], o.HoleCards[1], o.Board);
            double equidadBruta = EstimarEquidadConBeliefState(o, ctx.RivalesActivos, reloj);

            // Factor de Realizacion de Equidad Posicional (EQR: IP realiza ~105%, OOP realiza ~91% en botes multijugador)
            double factorEqr = ctx.EstoyEnPosicion
                ? 1.04
                : Math.Max(0.89, 0.96 - 0.025 * Math.Max(0, ctx.RivalesActivos - 1));

            double equidadEfectiva = Clamp01(equidadBruta * factorEqr + potencialDraws);

            // 4. Busqueda de Quietud (Quiescence Search - Russell & Norvig):
            // Proyecta el costo efectivo para alcanzar un nodo quieto cuando quedan subidas disponibles en la calle.
            double potOddsEfectivas = CalcularPotOddsConQuietud(o, agresionAgresor, ctx.RivalesActivos, out double costoQuietudNorm);

            // 5. Inferencia de la Red Neuronal de Valor (MLP 16->12->3 entrenada con Double Q-Learning + TD(lambda))
            EvaluarRedDeValorMlp(
                equidadEfectiva,
                potOddsEfectivas,
                o,
                ctx,
                vpipAgresor,
                agresionAgresor,
                foldRateMesa,
                potencialDraws,
                costoQuietudNorm,
                fuerzaPreflop,
                out double deltaFold,
                out double deltaCall,
                out double deltaRaise);

            // 6. Sintesis de Utilidad Esperada (EV + Red de Valor + Controlador de Supervivencia Top-3)
            return SeleccionarAccionPostflop(
                o,
                ctx,
                equidadEfectiva,
                potOddsEfectivas,
                potencialDraws,
                vpipAgresor,
                agresionAgresor,
                foldRateMesa,
                deltaFold,
                deltaCall,
                deltaRaise);
        }
        catch
        {
            // Respaldo a prueba de fallos: nunca regalar fold si pasar es gratis.
            return (o != null && o.ToCall == 0) ? ActionType.CALL : ActionType.FOLD;
        }
    }

    /// <summary>
    /// Actualizacion Bayesiana del Estado de Creencia al finalizar cada mano (IHandObserver.OnHandEnd).
    /// Se ejecuta en O(acciones + asientos) (< 0.1 ms).
    /// </summary>
    public void OnHandEnd(HandSummary s)
    {
        try
        {
            if (s == null || s.PlayerNames == null) return;

            int numAsientos = s.PlayerNames.Count;
            bool[] pusoVoluntarioPreflop = new bool[numAsientos];
            bool[] subioPreflop = new bool[numAsientos];
            bool[] agredioPostflop = new bool[numAsientos];

            // Nivel de apuestas por calle para saber si cada accion postflop enfrentaba una apuesta
            int[] nivelVisto = new int[numAsientos];
            Street calleActual = Street.Preflop;
            int nivelCalle = 0;

            if (s.Actions != null)
            {
                for (int i = 0; i < s.Actions.Count; i++)
                {
                    ActionRecord a = s.Actions[i];
                    int seat = a.Seat;
                    if (seat < 0 || seat >= numAsientos) continue;

                    if (a.Street != calleActual)
                    {
                        calleActual = a.Street;
                        nivelCalle = 0;
                        for (int k = 0; k < numAsientos; k++) nivelVisto[k] = 0;
                    }

                    bool agresiva = a.Kind == ActionKind.Bet || a.Kind == ActionKind.Raise;
                    bool enfrentabaApuesta = nivelCalle > nivelVisto[seat];
                    if (agresiva) nivelCalle++;
                    nivelVisto[seat] = nivelCalle;

                    if (seat == s.MySeat) continue;
                    if (a.Kind == ActionKind.SmallBlind || a.Kind == ActionKind.BigBlind) continue;

                    string nombreActor = s.PlayerNames[seat];
                    if (string.IsNullOrEmpty(nombreActor)) continue;
                    PerfilRival pActor = ObtenerOCrearPerfil(nombreActor);

                    pActor.AccionesTotales++;
                    if (agresiva)
                    {
                        pActor.ApuestasSubidas++;
                    }
                    else if (a.Kind == ActionKind.Fold)
                    {
                        pActor.FoldsObservados++;
                    }

                    if (a.Street == Street.Preflop)
                    {
                        if (a.Kind == ActionKind.Call || agresiva) pusoVoluntarioPreflop[seat] = true;
                        if (agresiva) subioPreflop[seat] = true;
                    }
                    else
                    {
                        if (agresiva) agredioPostflop[seat] = true;
                        if (enfrentabaApuesta)
                        {
                            pActor.EnfrentoApuestaPostflop++;
                            if (a.Kind == ActionKind.Fold) pActor.FoldAnteApuestaPostflop++;
                        }
                    }
                }
            }

            for (int seat = 0; seat < numAsientos; seat++)
            {
                if (seat == s.MySeat) continue;

                string nombre = s.PlayerNames[seat];
                if (string.IsNullOrEmpty(nombre)) continue;
                if (s.StacksBefore != null && seat < s.StacksBefore.Count && s.StacksBefore[seat] == 0) continue;

                PerfilRival p = ObtenerOCrearPerfil(nombre);
                p.ManosObservadas++;
                if (pusoVoluntarioPreflop[seat]) p.VpipConteo++;
                if (subioPreflop[seat]) p.PfrConteo++;

                // Aprendizaje por prediccion en showdown: la agresion postflop del rival era valor o farol
                if (agredioPostflop[seat] && s.CardsOf(seat) != null)
                {
                    HandCategory cat = HandEvaluator.GetCategory(s.HandValues[seat]);
                    p.ShowdownsTrasAgresion++;
                    if (cat >= HandCategory.TwoPair) p.FuerteTrasAgresion++;
                    else if (cat == HandCategory.HighCard) p.FarolTrasAgresion++;
                }
            }
        }
        catch
        {
            // Silenciar cualquier anomalia en telemetria para proteger la estabilidad en la Arena.
        }
    }

    // =================================================================================================
    // MODULO 1: DECISION PREFLOP (BLUEPRINT 6-MAX + CONCEPTO DE BRECHA + ROBO/DEFENSA DE CIEGAS)
    // =================================================================================================
    private ActionType DecidirPreflop(
        PlayerObservation o,
        ContextoTorneo ctx,
        double fuerzaPreflop,
        double vpipAgresor,
        double agresionAgresor,
        double foldRateMesa,
        Stopwatch reloj)
    {
        // Estimacion rapida de equidad Monte Carlo preflop con muestra controlada (corte <= 60 ms en preflop)
        double equidadMc = EstimarEquidadConBeliefState(o, ctx.RivalesActivos, reloj, 45);
        double fuerzaCombinada = 0.62 * fuerzaPreflop + 0.38 * equidadMc;

        // Umbral de apertura por posicion en 6-Max (prohibido open-limp: si abrimos el bote, abrimos con RAISE)
        // PosicionNorm va de 0.0 (UTG/SB temprano) a 1.0 (Button)
        double umbralApertura = _p[OffsetEscalares + 0] - _p[OffsetEscalares + 1] * ctx.PosicionNorm;

        // Ajuste por tendencia de abandono de la mesa (robo de ciegas mas amplio si la mesa es cerrada)
        if (foldRateMesa > 0.45 && ctx.PosicionNorm >= 0.60)
        {
            umbralApertura -= 0.05;
        }

        // Ajuste del Controlador de Supervivencia Top-3 (ICM de 30 manos)
        if (ctx.EnZonaSeguraFinal)
        {
            umbralApertura += 0.07; // Proteger clasificacion y StackHistory en las ultimas manos
        }
        else if (ctx.NecesitaRemontar)
        {
            umbralApertura -= 0.04; // Buscar botes con ventaja posicional para entrar al Top-3
        }

        bool nadieSubio = o.BetsThisStreet <= 1;

        if (nadieSubio)
        {
            // Si nadie ha subido (solo ciegas o limpers):
            if (o.CanRaise && fuerzaPreflop >= umbralApertura)
            {
                return ActionType.RAISE;
            }

            // Si estamos en la ciega grande con opcion gratis:
            if (o.ToCall == 0)
            {
                return ActionType.CALL;
            }

            // Completar desde la ciega pequena (ToCall == SmallBlind) con manos especulativas conectadas/suited
            if (o.Seat == o.SmallBlindSeat && o.ToCall <= o.SmallBlind)
            {
                double potOddsSb = o.PotOdds;
                if (fuerzaCombinada >= potOddsSb + 0.04 && !ctx.EnZonaSeguraFinal)
                {
                    return ActionType.CALL;
                }
            }

            // Over-limp / defensa de BB ante un incremento minimo solo si las pot odds son muy favorables
            if (o.ToCall <= o.SmallBlind && equidadMc >= o.PotOdds + 0.06)
            {
                return ActionType.CALL;
            }

            return ActionType.FOLD;
        }

        // Enfrentando una subida preflop (2-bet, 3-bet o 4-bet cap): Aplicacion del Concepto de Brecha (Gap Concept)
        int nivelApuestas = o.BetsThisStreet; // 2 = 2-bet, 3 = 3-bet, 4 = cap

        // Si el agresor es muy activo (VPIP o Agresion altos), estrechamos la brecha;
        // si el agresor es Nit / Tight, ampliamos la brecha.
        double ajusteAgresor = (vpipAgresor - 0.28) * 0.22 + (agresionAgresor - 0.35) * 0.12;
        double umbral3Bet = _p[OffsetEscalares + 2] + _p[OffsetEscalares + 3] * Math.Max(0, nivelApuestas - 2) - ajusteAgresor;
        double umbralCallSubida = _p[OffsetEscalares + 4] + _p[OffsetEscalares + 5] * Math.Max(0, nivelApuestas - 2) - ajusteAgresor;

        if (ctx.EnZonaSeguraFinal)
        {
            umbral3Bet += 0.08;
            umbralCallSubida += 0.07;
        }

        if (o.CanRaise && fuerzaPreflop >= umbral3Bet && equidadMc >= _p[OffsetEscalares + 6])
        {
            return ActionType.RAISE;
        }

        if (o.ToCall == 0)
        {
            return ActionType.CALL;
        }

        // Defensa de Ciega Grande (BB) o llamada en posicion con buenas pot odds e implied odds
        double bonoPosicionOCiega = (ctx.EstoyEnPosicion || o.Seat == o.BigBlindSeat) ? 0.03 : -0.02;
        if (fuerzaPreflop + bonoPosicionOCiega >= umbralCallSubida && equidadMc + 0.03 >= o.PotOdds)
        {
            return ActionType.CALL;
        }

        return ActionType.FOLD;
    }

    // =================================================================================================
    // MODULO 2: SINTESIS DE ACCION POSTFLOP (POT ODDS + QUIESCENCE + MLP + SUPERVIVENCIA TOP-3)
    // =================================================================================================
    private ActionType SeleccionarAccionPostflop(
        PlayerObservation o,
        ContextoTorneo ctx,
        double equidadEfectiva,
        double potOddsEfectivas,
        double potencialDraws,
        double vpipAgresor,
        double agresionAgresor,
        double foldRateMesa,
        double deltaFold,
        double deltaCall,
        double deltaRaise)
    {
        int rivales = Math.Max(1, ctx.RivalesActivos);
        double equidadMediaNeutral = 1.0 / (rivales + 1.0);

        // Umbral base para apostar/subir por valor o semi-bluff
        double umbralRaise = Math.Max(_p[OffsetEscalares + 7], equidadMediaNeutral + _p[OffsetEscalares + 8]);

        // Ajuste contra Calling Stations: exigir valor real solido, cero faroles puros
        if (vpipAgresor > 0.45 && agresionAgresor < 0.28)
        {
            umbralRaise -= 0.03; // Valor mas fino con manos hechas, pero sin inflar con aire
        }

        // Ajuste contra Maniacos (AlwaysRaise): en calles tempranas hacer call-down con manos medias y subir fuerte con manos monstruo
        bool contraManiaco = agresionAgresor > 0.54;
        if (contraManiaco && o.BetsThisStreet >= 2)
        {
            umbralRaise += 0.05;
        }

        // Ajuste por ventaja de la Red de Valor MLP
        double impulsoMlpRaise = (deltaRaise - deltaCall) * _p[OffsetEscalares + 9];
        double impulsoMlpCall = (deltaCall - deltaFold) * _p[OffsetEscalares + 10];

        // Ajuste del Controlador de Supervivencia Top-3
        if (ctx.EnZonaSeguraFinal)
        {
            umbralRaise += 0.08;
            impulsoMlpCall -= 0.03;
        }
        else if (ctx.NecesitaRemontar)
        {
            umbralRaise -= 0.04;
        }

        // Evaluacion de Semi-Bluff y Apuesta de Continuacion (C-Bet) cuando nadie ha apostado en la calle actual
        if (!o.IsFacingBet && o.CanRaise)
        {
            if (equidadEfectiva + impulsoMlpRaise >= umbralRaise)
            {
                return ActionType.RAISE;
            }

            // Apuesta por fold equity (Teoria de la Utilidad, AIMA 16): comparar la utilidad esperada de apostar
            // contra la de pasar, usando la probabilidad de que TODOS los rivales activos se retiren.
            if (!ctx.EnZonaSeguraFinal && rivales <= 2 && (FarolEnRiver || o.Street != Street.River)
                && ApostarPorFoldEquityConviene(o, equidadEfectiva))
            {
                return ActionType.RAISE;
            }

            return ActionType.CALL; // Check gratis
        }

        // Enfrentando una apuesta o subida en la calle actual
        if (o.CanRaise && equidadEfectiva + impulsoMlpRaise >= umbralRaise + 0.05 * o.BetsThisStreet)
        {
            return ActionType.RAISE;
        }

        if (o.ToCall == 0)
        {
            return ActionType.CALL;
        }

        // Regla de Bluff-Catching contra Maniacos / Agresores extremos
        double bonoBluffCatch = 0.0;
        if (contraManiaco)
        {
            bonoBluffCatch = _p[OffsetEscalares + 11];
        }
        else if (agresionAgresor > 0.42)
        {
            bonoBluffCatch = _p[OffsetEscalares + 12];
        }

        // Probabilidades implicitas (Implied Odds) en Flop y Turn cuando tenemos proyectos fuertes
        double bonoImpliedOdds = 0.0;
        if (o.Street == Street.Flop && potencialDraws >= 0.07)
        {
            bonoImpliedOdds = _p[OffsetEscalares + 13];
        }
        else if (o.Street == Street.Turn && potencialDraws >= 0.05)
        {
            bonoImpliedOdds = _p[OffsetEscalares + 14];
        }

        if (equidadEfectiva + bonoBluffCatch + bonoImpliedOdds + impulsoMlpCall >= potOddsEfectivas)
        {
            return ActionType.CALL;
        }

        return ActionType.FOLD;
    }

    /// <summary>
    /// Utilidad esperada de apostar vs pasar cuando nadie ha apostado (sin contar re-subidas):
    ///   EU(apostar) = Pfold * Bote + (1 - Pfold) * (eq * (Bote + 2B) - B)
    ///   EU(pasar)   = eq * Bote
    /// Pfold = producto de la tasa de fold ante apuesta postflop de cada rival activo (estimador bayesiano).
    /// Nunca se farolea a una calling station comprobada.
    /// </summary>
    private bool ApostarPorFoldEquityConviene(PlayerObservation o, double equidad)
    {
        double pFoldTodos = 1.0;
        for (int i = 0; i < _numLecturas; i++)
        {
            if (_lecturasActivos[i].EsStation || _lecturasActivos[i].MuestrasFold < MinMuestrasFold) return false;
            pFoldTodos *= _lecturasActivos[i].FoldAnteApuesta * FactorConfianzaFold;
        }
        if (_numLecturas == 0) return false;

        double bote = o.Pot;
        double b = o.BetSize;
        double euApostar = pFoldTodos * bote + (1.0 - pFoldTodos) * (equidad * (bote + 2.0 * b) - b);
        double euPasar = equidad * bote;
        return euApostar > euPasar + MargenFoldEquityBb * o.BigBlind;
    }

    // =================================================================================================
    // MODULO 3: MONTE CARLO PONDERADO POR ESTADO DE CREENCIA (BELIEF STATE SAMPLING)
    // =================================================================================================
    private double EstimarEquidadConBeliefState(PlayerObservation o, int rivales, Stopwatch reloj, int limiteMsOpcional = PresupuestoSimulacionMs)
    {
        int limiteMs = Math.Min(limiteMsOpcional, PresupuestoSimulacionMs);

        for (int i = 0; i < Card.DeckSize; i++) _cartasUsadas[i] = false;

        Card miC0 = o.HoleCards[0];
        Card miC1 = o.HoleCards[1];
        _cartasUsadas[miC0.Index] = true;
        _cartasUsadas[miC1.Index] = true;

        int cartasBoard = o.Board != null ? o.Board.Count : 0;
        for (int i = 0; i < cartasBoard; i++)
        {
            Card bc = o.Board[i];
            _cartasUsadas[bc.Index] = true;
            _boardSimulado[i] = bc;
        }

        int disponibles = 0;
        for (int i = 0; i < Card.DeckSize; i++)
        {
            if (!_cartasUsadas[i])
            {
                _mazoDisponible[disponibles++] = i;
            }
        }

        // Construir la lectura (perfil + acciones de esta mano) de cada rival activo
        ConstruirLecturasRivalesActivos(o, rivales);

        int faltanBoard = 5 - cartasBoard;
        int cartasNecesarias = faltanBoard + 2 * rivales;
        if (cartasNecesarias > disponibles)
        {
            rivales = Math.Max(1, (disponibles - faltanBoard) / 2);
            cartasNecesarias = faltanBoard + 2 * rivales;
        }

        double puntosAcumulados = 0.0;
        int simulaciones = 0;

        int maxSims = _simulacionesFijas > 0
            ? (limiteMsOpcional < PresupuestoSimulacionMs ? Math.Max(25, _simulacionesFijas / 4) : _simulacionesFijas)
            : MaxSimulaciones;

        while (simulaciones < maxSims)
        {
            if (_simulacionesFijas == 0)
            {
                // Verificar el reloj cada 32 iteraciones para minimizar overhead de sistema
                if ((simulaciones & 31) == 0 && simulaciones >= MinSimulaciones && reloj.ElapsedMilliseconds >= limiteMs)
                {
                    break;
                }
                if ((simulaciones & 63) == 0 && reloj.ElapsedMilliseconds >= PresupuestoMaximoMs)
                {
                    break;
                }
            }

            // Mezcla parcial de Fisher-Yates para el tablero restante
            for (int k = 0; k < faltanBoard; k++)
            {
                int j = k + _rng.Next(disponibles - k);
                int temp = _mazoDisponible[k];
                _mazoDisponible[k] = _mazoDisponible[j];
                _mazoDisponible[j] = temp;
                _boardSimulado[cartasBoard + k] = new Card(temp);
            }

            int cursorMazo = faltanBoard;
            int valorMio = HandEvaluator.Evaluate(miC0, miC1, _boardSimulado);
            int empates = 0;
            bool superado = false;

            for (int r = 0; r < rivales; r++)
            {
                Card rc0 = default;
                Card rc1 = default;

                // Muestreo por rechazo guiado por el Estado de Creencia: cada mano candidata se acepta con
                // probabilidad igual a su peso bajo el rango del rival (perfil + acciones de esta mano).
                for (int intento = 0; intento < IntentosRechazo; intento++)
                {
                    if (cursorMazo + 1 >= disponibles) break;
                    int idx0 = cursorMazo + _rng.Next(disponibles - cursorMazo);
                    int c0Val = _mazoDisponible[idx0];
                    _mazoDisponible[idx0] = _mazoDisponible[cursorMazo];
                    _mazoDisponible[cursorMazo] = c0Val;

                    int idx1 = (cursorMazo + 1) + _rng.Next(disponibles - (cursorMazo + 1));
                    int c1Val = _mazoDisponible[idx1];
                    _mazoDisponible[idx1] = _mazoDisponible[cursorMazo + 1];
                    _mazoDisponible[cursorMazo + 1] = c1Val;

                    rc0 = new Card(c0Val);
                    rc1 = new Card(c1Val);

                    if (r >= _numLecturas || intento == IntentosRechazo - 1
                        || _rng.NextDouble() < PesoEnRangoRival(ref _lecturasActivos[r], rc0, rc1, o.Board, cartasBoard))
                    {
                        break;
                    }
                }
                cursorMazo += 2;

                int valorRival = HandEvaluator.Evaluate(rc0, rc1, _boardSimulado);
                if (valorRival > valorMio)
                {
                    superado = true;
                    break;
                }
                if (valorRival == valorMio)
                {
                    empates++;
                }
            }

            if (!superado)
            {
                puntosAcumulados += 1.0 / (1 + empates);
            }
            simulaciones++;
        }

        return simulaciones == 0 ? 0.5 : puntosAcumulados / simulaciones;
    }

    private void ConstruirLecturasRivalesActivos(PlayerObservation o, int rivalesEsperados)
    {
        int idx = 0;
        if (o.Players != null)
        {
            for (int i = 0; i < o.Players.Count && idx < _lecturasActivos.Length; i++)
            {
                PublicPlayerState ps = o.Players[i];
                if (ps == null || ps.Seat == o.Seat || !ps.IsActive) continue;

                LecturaRival l = new LecturaRival
                {
                    Vpip = 0.28, Pfr = 0.15, Agresion = 0.32, Honestidad = 0.5, TasaFarol = 0.15, FoldAnteApuesta = 0.40
                };
                if (!string.IsNullOrEmpty(ps.Name) && _perfiles.TryGetValue(ps.Name, out PerfilRival perf))
                {
                    l.Vpip = perf.Vpip;
                    l.Pfr = perf.Pfr;
                    l.Agresion = perf.Agresion;
                    l.Honestidad = perf.Honestidad;
                    l.TasaFarol = perf.TasaFarol;
                    l.FoldAnteApuesta = perf.FoldAnteApuesta;
                    l.EsStation = perf.EsCallingStation;
                    l.MuestrasFold = perf.EnfrentoApuestaPostflop;
                }

                // Acciones de este rival en la mano actual (historial publico)
                if (o.ActionHistory != null)
                {
                    for (int k = 0; k < o.ActionHistory.Count; k++)
                    {
                        ActionRecord a = o.ActionHistory[k];
                        if (a.Seat != ps.Seat) continue;
                        bool agresiva = a.Kind == ActionKind.Bet || a.Kind == ActionKind.Raise;
                        if (a.Street == Street.Preflop)
                        {
                            if (a.Kind == ActionKind.Call || agresiva) l.PusoFichasPreflop = true;
                            if (agresiva) l.SubioPreflop = true;
                        }
                        else if (agresiva)
                        {
                            l.AgresionesPostflop++;
                        }
                        else if (a.Kind == ActionKind.Call)
                        {
                            l.PagosPostflop++;
                        }
                    }
                }

                _lecturasActivos[idx++] = l;
            }
        }
        _numLecturas = Math.Min(idx, rivalesEsperados);
    }

    /// <summary>
    /// Peso (0..1) de la mano (c0, c1) dentro del rango que creemos que tiene el rival, dadas sus acciones.
    /// Preflop: si subio, la mano debe estar en su top-PFR%; si pago, en su top-VPIP%.
    /// Postflop: cada apuesta/subida exige mano hecha o proyecto, salvo que sea un farolero o maniaco comprobado;
    /// cada pago descarta parte del aire, salvo que sea una calling station.
    /// </summary>
    private static double PesoEnRangoRival(ref LecturaRival l, Card c0, Card c1, IReadOnlyList<Card> board, int cartasBoard)
    {
        double peso = 1.0;

        // --- Rango preflop (percentil de la mano en la matriz 169) ---
        double percentil = PercentilPreflop(c0, c1);
        if (l.SubioPreflop)
        {
            double limite = Clamp(l.Pfr * 1.15, 0.06, 0.60);
            if (percentil > limite) peso *= 0.12;
        }
        else if (l.PusoFichasPreflop)
        {
            double limite = Clamp(l.Vpip * 1.10, 0.15, 0.95);
            if (percentil > limite) peso *= 0.25;
        }

        if (cartasBoard < 3 || (l.AgresionesPostflop == 0 && l.PagosPostflop == 0)) return peso;

        // --- Rango postflop: que tan bien conecta la mano con el tablero visible ---
        double conexion = ConexionConTablero(c0, c1, board, cartasBoard);

        if (l.AgresionesPostflop > 0 && l.Agresion < 0.60)
        {
            // Cuanto mas honesto se ha mostrado en showdown, menos aire y menos parejas debiles creemos.
            double pisoAire = Clamp(0.10 + 0.9 * l.TasaFarol, 0.08, 0.6);
            double pesoPareja = Clamp(1.15 - 0.6 * l.Honestidad, 0.45, 1.0);
            double f = conexion >= 1.0 ? 1.0
                     : conexion >= 0.7 ? pesoPareja
                     : conexion >= 0.45 ? 0.55
                     : pisoAire;
            peso *= l.AgresionesPostflop >= 2 ? f * f : f;
        }
        else if (l.PagosPostflop > 0 && !l.EsStation)
        {
            double f = conexion >= 0.45 ? 1.0 : 0.45;
            peso *= f;
        }
        return peso;
    }

    /// <summary>
    /// Conexion de una mano con el tablero visible: 1.0 = doble pareja o mejor; 0.7..0.9 = pareja que usa
    /// una carta propia (mas alta cuanto mejor la pareja); 0.5 = proyecto de color o escalera abierta; 0.2 = aire.
    /// </summary>
    private static double ConexionConTablero(Card c0, Card c1, IReadOnlyList<Card> board, int cartasBoard)
    {
        int valor = HandEvaluator.Evaluate(c0, c1, board);
        HandCategory cat = HandEvaluator.GetCategory(valor);
        if (cat >= HandCategory.TwoPair)
        {
            // Descartar dobles parejas / trios que vienen enteros del tablero
            int parejasBoard = 0;
            for (int i = 0; i < cartasBoard; i++)
                for (int j = i + 1; j < cartasBoard; j++)
                    if (board[i].Rank == board[j].Rank) parejasBoard++;
            if (parejasBoard == 0 || c0.Rank == c1.Rank || ComparteRango(c0, board, cartasBoard) || ComparteRango(c1, board, cartasBoard)
                || cat >= HandCategory.Straight)
            {
                return 1.0;
            }
        }

        int maxBoard = 0;
        for (int i = 0; i < cartasBoard; i++) if (board[i].Rank > maxBoard) maxBoard = board[i].Rank;

        if (c0.Rank == c1.Rank && c0.Rank > maxBoard) return 0.9; // sobrepareja
        bool p0 = ComparteRango(c0, board, cartasBoard);
        bool p1 = ComparteRango(c1, board, cartasBoard);
        if (p0 || p1)
        {
            int rangoPareja = p0 ? c0.Rank : c1.Rank;
            if (p0 && p1) rangoPareja = Math.Max(c0.Rank, c1.Rank);
            return rangoPareja == maxBoard ? 0.85 : 0.7;
        }
        if (c0.Rank == c1.Rank) return 0.7; // pareja de bolsillo bajo el tablero

        if (cartasBoard < 5)
        {
            int mismoPalo0 = 0, mismoPalo1 = 0;
            for (int i = 0; i < cartasBoard; i++)
            {
                if (board[i].Suit == c0.Suit) mismoPalo0++;
                if (board[i].Suit == c1.Suit) mismoPalo1++;
            }
            bool proyectoColor = (c0.Suit == c1.Suit && mismoPalo0 >= 2) || mismoPalo0 >= 3 || mismoPalo1 >= 3;
            if (proyectoColor || TieneProyectoEscalera(c0, c1, board, cartasBoard)) return 0.5;
        }
        return 0.2;
    }

    private static bool ComparteRango(Card c, IReadOnlyList<Card> board, int cartasBoard)
    {
        for (int i = 0; i < cartasBoard; i++) if (board[i].Rank == c.Rank) return true;
        return false;
    }

    private static bool TieneProyectoEscalera(Card c0, Card c1, IReadOnlyList<Card> board, int cartasBoard)
    {
        int mascara = 0;
        mascara |= 1 << c0.Rank;
        mascara |= 1 << c1.Rank;
        for (int i = 0; i < cartasBoard; i++) mascara |= 1 << board[i].Rank;
        if ((mascara & (1 << 14)) != 0) mascara |= 1 << 1; // el As tambien cuenta como 1
        for (int inicio = 1; inicio <= 10; inicio++)
        {
            int cuenta = 0;
            bool usaPropia = false;
            for (int k = 0; k < 5; k++)
            {
                int r = inicio + k;
                if ((mascara & (1 << r)) == 0) continue;
                cuenta++;
                int rr = r == 1 ? 14 : r;
                if (rr == c0.Rank || rr == c1.Rank) usaPropia = true;
            }
            if (cuenta >= 4 && usaPropia) return true;
        }
        return false;
    }

    private static double PercentilPreflop(Card c0, Card c1)
    {
        return PercentilPreflop169[IndiceMatriz169(c0, c1)];
    }

    private static double[] CalcularPercentilesPreflop()
    {
        double[] percentil = new double[169];
        for (int i = 0; i < 169; i++)
        {
            double valor = ParametrosBase[OffsetPreflop + i];
            double combosMejores = 0;
            for (int j = 0; j < 169; j++)
            {
                if (ParametrosBase[OffsetPreflop + j] >= valor) combosMejores += CombosDeCelda(j);
            }
            percentil[i] = combosMejores / 1326.0;
        }
        return percentil;
    }

    private static int CombosDeCelda(int indice)
    {
        int fila = indice / 13, col = indice % 13;
        return fila == col ? 6 : (fila < col ? 4 : 12);
    }

    // =================================================================================================
    // MODULO 4: BUSQUEDA DE QUIETUD (QUIESCENCE SEARCH) Y EQUIDAD DE PROYECTOS / BACKDOOR
    // =================================================================================================
    private static double CalcularPotOddsConQuietud(
        PlayerObservation o,
        double agresionAgresor,
        int rivalesActivos,
        out double costoQuietudNorm)
    {
        if (o.ToCall <= 0)
        {
            costoQuietudNorm = 0.0;
            return 0.0;
        }

        // En Limit Hold'em, si la calle no ha llegado al Cap (4 apuestas) y quedan oponentes agresivos por hablar,
        // pagar una apuesta en un nodo no quieto nos expone a re-subidas (Efecto Horizonte de Russell & Norvig).
        int apuestasRestantesCap = Math.Max(0, o.MaxBetsPerStreet - o.BetsThisStreet);
        double probGuerraSubidas = Clamp01((agresionAgresor - 0.22) * 0.65 * Math.Min(2, rivalesActivos));
        double sobrecostoQuietud = apuestasRestantesCap > 0
            ? o.BetSize * 0.35 * probGuerraSubidas * Math.Min(2, apuestasRestantesCap)
            : 0.0;

        double costoEfectivo = o.ToCall + sobrecostoQuietud;
        double boteEfectivo = o.Pot + costoEfectivo;
        costoQuietudNorm = Clamp01(costoEfectivo / Math.Max(1.0, o.BetSize * 2.5));

        return boteEfectivo <= 0.0 ? 0.0 : Clamp01(costoEfectivo / boteEfectivo);
    }

    /// <summary>
    /// Cuantifica la equidad latente de proyectos directos (OESD, Gutshot, Flush Draw) y proyectos Backdoor (4% a 5% en Flop)
    /// documentada en la teoria de Limit Hold'em 6-Max.
    /// </summary>
    private static double EvaluarPotencialProyectosYBackdoor(Card c0, Card c1, IReadOnlyList<Card> board)
    {
        if (board == null || board.Count < 3 || board.Count >= 5)
        {
            return 0.0;
        }

        int[] conteoPalos = new int[4];
        bool[] mascaraRangos = new bool[15];

        AcumularCartaEnProyecto(c0, conteoPalos, mascaraRangos);
        AcumularCartaEnProyecto(c1, conteoPalos, mascaraRangos);
        for (int i = 0; i < board.Count; i++)
        {
            AcumularCartaEnProyecto(board[i], conteoPalos, mascaraRangos);
        }

        double bono = 0.0;
        int maxPalo = 0;
        for (int s = 0; s < 4; s++)
        {
            if (conteoPalos[s] > maxPalo) maxPalo = conteoPalos[s];
        }

        bool misCartasParticipanPalo = (conteoPalos[(int)c0.Suit] == maxPalo) || (conteoPalos[(int)c1.Suit] == maxPalo);
        if (misCartasParticipanPalo)
        {
            if (maxPalo == 4)
            {
                // Proyecto de color directo (9 outs)
                bono += board.Count == 3 ? 0.045 : 0.025;
            }
            else if (maxPalo == 3 && board.Count == 3)
            {
                // Proyecto de color Backdoor en el Flop (~4.16% de completarse en el river)
                bono += 0.028;
            }
        }

        // Evaluar conectividad para escalera (ventana de 5 rangos consecutivos)
        int maxEnVentana5 = 0;
        for (int inicio = 1; inicio <= 10; inicio++)
        {
            int cuenta = 0;
            for (int offset = 0; offset < 5; offset++)
            {
                int r = (inicio + offset == 1) ? 14 : (inicio + offset);
                if (mascaraRangos[r]) cuenta++;
            }
            if (cuenta > maxEnVentana5) maxEnVentana5 = cuenta;
        }

        if (maxEnVentana5 == 4)
        {
            bono += board.Count == 3 ? 0.032 : 0.018;
        }
        else if (maxEnVentana5 == 3 && board.Count == 3 && Math.Abs(c0.Rank - c1.Rank) <= 4)
        {
            // Proyecto de escalera Backdoor en el Flop
            bono += 0.016;
        }

        return Math.Min(0.09, bono);
    }

    private static void AcumularCartaEnProyecto(Card c, int[] conteoPalos, bool[] mascaraRangos)
    {
        int s = (int)c.Suit;
        if (s >= 0 && s < 4) conteoPalos[s]++;
        if (c.Rank >= 2 && c.Rank <= 14) mascaraRangos[c.Rank] = true;
    }

    // =================================================================================================
    // MODULO 5: INFERENCIA DE LA RED DE VALOR MLP (16 -> 12 -> 3) EN C# PURO
    // =================================================================================================
    private void EvaluarRedDeValorMlp(
        double equidadEfectiva,
        double potOddsEfectivas,
        PlayerObservation o,
        ContextoTorneo ctx,
        double vpipAgresor,
        double agresionAgresor,
        double foldRateMesa,
        double potencialDraws,
        double costoQuietudNorm,
        double fuerzaPreflop,
        out double deltaFold,
        out double deltaCall,
        out double deltaRaise)
    {
        _mlpX[0] = equidadEfectiva;
        _mlpX[1] = potOddsEfectivas;
        _mlpX[2] = equidadEfectiva - potOddsEfectivas;
        _mlpX[3] = ((int)o.Street) / 3.0;
        _mlpX[4] = o.MaxBetsPerStreet > 0 ? o.BetsThisStreet / (double)o.MaxBetsPerStreet : 0.0;
        _mlpX[5] = ctx.RivalesActivos / 5.0;
        _mlpX[6] = ctx.PosicionNorm;
        _mlpX[7] = Clamp01(o.Pot / Math.Max(1.0, o.MyStack + o.Pot));
        _mlpX[8] = vpipAgresor;
        _mlpX[9] = agresionAgresor;
        _mlpX[10] = foldRateMesa;
        _mlpX[11] = potencialDraws * 10.0;
        _mlpX[12] = costoQuietudNorm;
        _mlpX[13] = ctx.PresionBurbuja;
        _mlpX[14] = ctx.ProgresoMesa;
        _mlpX[15] = fuerzaPreflop;

        for (int j = 0; j < 12; j++)
        {
            double suma = _p[OffsetB1 + j];
            int offset = OffsetW1 + j * 16;
            for (int i = 0; i < 16; i++)
            {
                suma += _p[offset + i] * _mlpX[i];
            }
            _mlpH[j] = Math.Tanh(suma);
        }

        for (int k = 0; k < 3; k++)
        {
            double suma = _p[OffsetB2 + k];
            for (int j = 0; j < 12; j++)
            {
                suma += _p[OffsetW2 + j * 3 + k] * _mlpH[j];
            }
            _mlpY[k] = Math.Tanh(suma);
        }

        deltaFold = _mlpY[0];
        deltaCall = _mlpY[1];
        deltaRaise = _mlpY[2];
    }

    // =================================================================================================
    // MODULO 6: CONTROLADOR DE SUPERVIVENCIA TOP-3 (ICM DE 30 MANOS Y DESEMPATE STACKHISTORY)
    // =================================================================================================
    private static ContextoTorneo AnalizarContextoTorneo(PlayerObservation o)
    {
        ContextoTorneo ctx = new ContextoTorneo();
        ctx.RivalesActivos = Math.Max(1, o.ActivePlayerCount - 1);

        int conFichas = 0;
        int mejorStackQueYo = 0;
        int totalMiStackEfectivo = o.MyStack + o.MyCommittedThisHand;

        int[] stacksMesa = new int[10];
        int nSeats = o.Players != null ? o.Players.Count : 0;

        for (int i = 0; i < nSeats; i++)
        {
            PublicPlayerState ps = o.Players[i];
            if (ps == null) continue;
            int stackTotal = ps.Stack + ps.CommittedThisHand;
            if (stackTotal > 0 || ps.IsInHand)
            {
                stacksMesa[conFichas++] = stackTotal;
                if (ps.Seat != o.Seat && stackTotal > totalMiStackEfectivo)
                {
                    mejorStackQueYo++;
                }
            }
        }

        ctx.JugadoresConFichas = Math.Max(2, conFichas);
        ctx.MiPuestoActual = mejorStackQueYo + 1;
        ctx.CuposClasificacion = Math.Max(1, Math.Min(3, ctx.JugadoresConFichas - 1));

        // Ordenar stacks descendente para medir distancia a la burbuja de clasificacion Top-N
        for (int i = 0; i < conFichas - 1; i++)
        {
            for (int j = i + 1; j < conFichas; j++)
            {
                if (stacksMesa[j] > stacksMesa[i])
                {
                    int tmp = stacksMesa[i];
                    stacksMesa[i] = stacksMesa[j];
                    stacksMesa[j] = tmp;
                }
            }
        }

        int idxBurbuja = Math.Min(conFichas - 1, ctx.CuposClasificacion);
        int stackCorteEliminacion = conFichas > ctx.CuposClasificacion ? stacksMesa[idxBurbuja] : 0;
        double bb = Math.Max(1, o.BigBlind);

        ctx.MargenSobreBurbujaBb = (totalMiStackEfectivo - stackCorteEliminacion) / bb;
        ctx.ProgresoMesa = Clamp01(o.HandNumber / 30.0);

        // Recta final de la mesa (desde ManoInicioRectaFinal hasta la 30): proteger clasificacion Top-3 y regla de desempate StackHistory
        bool rectaFinal = o.HandNumber >= ManoInicioRectaFinal;
        ctx.EnZonaSeguraFinal = rectaFinal
            && ctx.MiPuestoActual <= ctx.CuposClasificacion
            && ctx.MargenSobreBurbujaBb >= 12.0;

        ctx.NecesitaRemontar = rectaFinal
            && ctx.MiPuestoActual > ctx.CuposClasificacion
            && ctx.MargenSobreBurbujaBb < 0.0;

        if (ctx.EnZonaSeguraFinal)
        {
            ctx.PresionBurbuja = 1.0;
        }
        else if (ctx.NecesitaRemontar)
        {
            ctx.PresionBurbuja = -1.0;
        }
        else
        {
            ctx.PresionBurbuja = Clamp(ctx.MargenSobreBurbujaBb / 40.0, -0.8, 0.8);
        }

        // Posicion relativa al boton entre jugadores activos
        int n = Math.Max(2, nSeats);
        int distBoton = (o.Seat - o.ButtonSeat + n) % n;
        ctx.PosicionNorm = o.Seat == o.ButtonSeat ? 1.0 : Clamp01(distBoton / (double)Math.Max(1, n - 1));

        // Verificar si actuamos de ultimos en el postflop entre los jugadores activos
        ctx.EstoyEnPosicion = EsUltimoEnActuarPostflop(o);

        return ctx;
    }

    private static bool EsUltimoEnActuarPostflop(PlayerObservation o)
    {
        if (o.Seat == o.ButtonSeat) return true;
        if (o.Players == null || o.Players.Count == 0) return false;

        int n = o.Players.Count;
        int miOrden = DistanciaPostflopDesdeBoton(o.Seat, o.ButtonSeat, n);
        for (int i = 0; i < n; i++)
        {
            PublicPlayerState ps = o.Players[i];
            if (ps == null || ps.Seat == o.Seat || !ps.IsActive) continue;
            int ordenRival = DistanciaPostflopDesdeBoton(ps.Seat, o.ButtonSeat, n);
            if (ordenRival > miOrden) return false;
        }
        return true;
    }

    private static int DistanciaPostflopDesdeBoton(int seat, int buttonSeat, int totalSeats)
    {
        if (seat == buttonSeat) return totalSeats;
        return (seat - buttonSeat + totalSeats) % totalSeats;
    }

    // =================================================================================================
    // UTILIDADES DE EVALUACION ISOMORFICA Y PERFILAMIENTO
    // =================================================================================================
    private double EvaluarFuerzaPreflop(Card c0, Card c1)
    {
        return _p[OffsetPreflop + IndiceMatriz169(c0, c1)];
    }

    public static double EvaluarFuerzaPreflopIsomorfica(Card c0, Card c1)
    {
        return ParametrosBase[OffsetPreflop + IndiceMatriz169(c0, c1)];
    }

    private static int IndiceMatriz169(Card c0, Card c1)
    {
        int r0 = ClampInt(c0.Rank - 2, 0, 12);
        int r1 = ClampInt(c1.Rank - 2, 0, 12);

        int fila;
        int col;
        if (r0 == r1)
        {
            fila = r0;
            col = r1;
        }
        else if (c0.Suit == c1.Suit)
        {
            // Suited: triangulo superior (fila < col)
            fila = Math.Min(r0, r1);
            col = Math.Max(r0, r1);
        }
        else
        {
            // Offsuit: triangulo inferior (fila > col)
            fila = Math.Max(r0, r1);
            col = Math.Min(r0, r1);
        }

        return fila * 13 + col;
    }

    private void ObtenerMetricasMesaActiva(
        PlayerObservation o,
        out double vpipAgresor,
        out double agresionAgresor,
        out double foldRateMesa,
        out int cantidadActivos)
    {
        vpipAgresor = 0.28;
        agresionAgresor = 0.32;
        foldRateMesa = 0.38;
        cantidadActivos = Math.Max(1, o.ActivePlayerCount - 1);

        string nombreUltimoAgresor = null;
        if (o.ActionHistory != null)
        {
            for (int i = o.ActionHistory.Count - 1; i >= 0; i--)
            {
                ActionRecord a = o.ActionHistory[i];
                if (a.Seat != o.Seat && (a.Kind == ActionKind.Bet || a.Kind == ActionKind.Raise))
                {
                    nombreUltimoAgresor = a.PlayerName;
                    break;
                }
            }
        }

        if (!string.IsNullOrEmpty(nombreUltimoAgresor) && _perfiles.TryGetValue(nombreUltimoAgresor, out PerfilRival pAgresor))
        {
            vpipAgresor = pAgresor.Vpip;
            agresionAgresor = pAgresor.Agresion;
        }

        if (o.Players != null)
        {
            double sumaFold = 0.0;
            int contados = 0;
            for (int i = 0; i < o.Players.Count; i++)
            {
                PublicPlayerState ps = o.Players[i];
                if (ps == null || ps.Seat == o.Seat || !ps.IsActive) continue;
                if (!string.IsNullOrEmpty(ps.Name) && _perfiles.TryGetValue(ps.Name, out PerfilRival p))
                {
                    sumaFold += p.TasaFold;
                    if (nombreUltimoAgresor == null)
                    {
                        vpipAgresor = p.Vpip;
                        agresionAgresor = p.Agresion;
                    }
                }
                else
                {
                    sumaFold += 0.38;
                }
                contados++;
            }
            if (contados > 0)
            {
                foldRateMesa = sumaFold / contados;
            }
        }
    }

    private PerfilRival ObtenerOCrearPerfil(string nombre)
    {
        if (!_perfiles.TryGetValue(nombre, out PerfilRival p))
        {
            p = new PerfilRival();
            _perfiles[nombre] = p;
        }
        return p;
    }

    private static double Clamp01(double v) => v < 0.0 ? 0.0 : (v > 1.0 ? 1.0 : v);
    private static double Clamp(double v, double min, double max) => v < min ? min : (v > max ? max : v);
    private static int ClampInt(int v, int min, int max) => v < min ? min : (v > max ? max : v);
}
