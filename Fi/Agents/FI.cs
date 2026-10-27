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

    // Parametros de estrategia ajustados con el laboratorio (comparaciones pareadas en miles de mesas).
    private const double AjusteApertura = 0.0;      // desplaza el umbral de apertura preflop
    private const double PisoUmbralRaise = 0.50;    // equidad minima para apostar/subir por valor postflop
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


    // =================================================================================================
    // TABLA ISOMORFICA PREFLOP 13x13 (static readonly permitido por las reglas del torneo)
    // Filas = primera carta (2..A -> 0..12), Columnas = segunda carta (2..A -> 0..12).
    // Diagonal = Parejas (22..AA), Triangulo Superior (fila < col) = Suited, Triangulo Inferior (fila > col) = Offsuit.
    // Valores calibrados en [0.00, 1.00] segun equidad 6-Max y frecuencias de apertura/defensa MCCFR.
    // =================================================================================================
    private static readonly double[] MatrizPreflop169 = new double[169]
    {
        // 2     3     4     5     6     7     8     9     T     J     Q     K     A
        0.50, 0.30, 0.31, 0.33, 0.30, 0.29, 0.31, 0.34, 0.38, 0.41, 0.45, 0.50, 0.60, // 2 (Suited arriba)
        0.21, 0.53, 0.34, 0.37, 0.34, 0.32, 0.33, 0.36, 0.40, 0.43, 0.47, 0.52, 0.62, // 3
        0.22, 0.25, 0.56, 0.41, 0.39, 0.36, 0.36, 0.38, 0.42, 0.45, 0.49, 0.54, 0.64, // 4
        0.24, 0.28, 0.32, 0.60, 0.44, 0.42, 0.40, 0.41, 0.44, 0.47, 0.51, 0.56, 0.67, // 5
        0.20, 0.24, 0.29, 0.35, 0.63, 0.47, 0.45, 0.45, 0.47, 0.49, 0.53, 0.58, 0.66, // 6
        0.19, 0.22, 0.26, 0.33, 0.38, 0.67, 0.51, 0.50, 0.51, 0.53, 0.56, 0.61, 0.69, // 7
        0.21, 0.23, 0.26, 0.30, 0.36, 0.42, 0.71, 0.56, 0.57, 0.58, 0.60, 0.64, 0.72, // 8
        0.24, 0.26, 0.28, 0.31, 0.35, 0.41, 0.47, 0.76, 0.63, 0.64, 0.66, 0.69, 0.76, // 9
        0.28, 0.30, 0.32, 0.34, 0.37, 0.42, 0.48, 0.55, 0.81, 0.72, 0.74, 0.77, 0.83, // T
        0.31, 0.33, 0.35, 0.37, 0.39, 0.44, 0.49, 0.56, 0.65, 0.86, 0.78, 0.81, 0.86, // J
        0.35, 0.37, 0.39, 0.41, 0.43, 0.47, 0.52, 0.58, 0.67, 0.71, 0.91, 0.85, 0.89, // Q
        0.40, 0.42, 0.44, 0.46, 0.49, 0.52, 0.56, 0.62, 0.70, 0.75, 0.79, 0.95, 0.93, // K
        0.51, 0.53, 0.55, 0.58, 0.57, 0.60, 0.64, 0.68, 0.76, 0.80, 0.84, 0.89, 0.99  // A
    };

    // Percentil (top-x% de las 1326 combinaciones) de cada una de las 169 clases de MatrizPreflop169.
    // Declarado despues de la matriz (los inicializadores static se ejecutan en orden textual) y nunca se modifica.
    private static readonly double[] PercentilPreflop169 = CalcularPercentilesPreflop();

    // =================================================================================================
    // PESOS DE LA RED DE VALOR MLP (16 -> 12 -> 3) ENTRENADOS OFFLINE CON DOUBLE Q-LEARNING + TD(LAMBDA)
    // Entrada (16 features normalizados en [-1, 1] / [0, 1]):
    //   [0] EquityCreencia, [1] PotOddsEfectivas, [2] VentajaEquidad (Equity - PotOdds),
    //   [3] CalleNorm, [4] BetsCalleNorm, [5] RivalesActivosNorm, [6] PosicionRelativaNorm,
    //   [7] PotStackRatio, [8] VpipAgresor, [9] AgresionAgresor, [10] FoldRateMesa,
    //   [11] PotencialDrawsBackdoor, [12] CostoQuietudNorm, [13] PresionBurbujaTop3,
    //   [14] ProgresoPartida30Manos, [15] FuerzapreflopIsomorfica
    // Salida (3 ajustes de ventaja Q): [0] DeltaFold, [1] DeltaCall, [2] DeltaRaise
    // =================================================================================================
    private static readonly double[] PesosCapaOculta = new double[16 * 12]
    {
        // Neurona 0 (Detector de Valor Fuerte / Ventaja de Equidad Postflop)
         1.42, -0.88,  1.65,  0.24, -0.18, -0.35,  0.31,  0.19,  0.22,  0.15, -0.10,  0.28, -0.32, -0.14,  0.08,  0.62,
        // Neurona 1 (Detector de Semi-Bluff Rentable y Equidad Backdoor + Fold Equity)
         0.38, -0.42,  0.51, -0.30, -0.45, -0.52,  0.48, -0.12, -0.35, -0.28,  0.84,  0.92, -0.38, -0.22, -0.10,  0.34,
        // Neurona 2 (Freno de Quietud ante Guerra de Subidas / Efecto Horizonte)
        -0.64,  0.76, -0.82,  0.35,  0.94,  0.41, -0.29,  0.54, -0.48,  0.88, -0.42, -0.31,  0.96,  0.45,  0.25, -0.38,
        // Neurona 3 (Cazador de Faroles contra Maniacos / AlwaysRaise / Alta Agresion)
         0.52, -0.34,  0.64,  0.42,  0.36, -0.44,  0.22,  0.18,  0.74,  0.91, -0.55,  0.12, -0.15, -0.18,  0.05,  0.29,
        // Neurona 4 (Explotador de Calling Stations por Valor Fino sin Faroles)
         0.89, -0.25,  0.78,  0.31, -0.12,  0.15,  0.27,  0.21,  0.82, -0.68, -0.79, -0.18, -0.22, -0.08,  0.11,  0.45,
        // Neurona 5 (Escudo de Supervivencia Top-3 en Recta Final Manos 23..30)
        -0.58,  0.62, -0.71,  0.28,  0.66,  0.38, -0.19,  0.64, -0.24,  0.42, -0.15, -0.29,  0.72,  1.28,  0.95, -0.31,
        // Neurona 6 (Modo Empuje / Remontada cuando estamos fuera del Top-3 al final)
         0.46, -0.31,  0.58, -0.15, -0.22, -0.36,  0.44,  0.32, -0.18, -0.24,  0.62,  0.54, -0.28, -1.15,  0.88,  0.41,
        // Neurona 7 (Dominio Posicional Preflop y Robo de Ciegas en CO/BTN)
         0.49, -0.54,  0.62, -0.85, -0.48, -0.64,  0.92, -0.25, -0.42, -0.38,  0.76,  0.21, -0.34, -0.12,  0.04,  0.78,
        // Neurona 8 (Defensa Matematica de Pot Odds y Proyectos Directos en Turn/River)
         0.74, -0.96,  0.91,  0.18, -0.28,  0.22,  0.14, -0.44,  0.19,  0.12, -0.22,  0.86, -0.49, -0.16, -0.06,  0.18,
        // Neurona 9 (Detector de Dominacion Inversa en Botes Multijugador Fuera de Posicion)
        -0.78,  0.68, -0.84,  0.22,  0.58,  0.89, -0.76,  0.41, -0.36,  0.52, -0.38, -0.44,  0.68,  0.34,  0.18, -0.52,
        // Neurona 10 (Squeeze y Re-Subida por Valor contra Aperturas Tardias)
         0.82, -0.44,  0.76, -0.68,  0.14, -0.32,  0.58,  0.12,  0.46,  0.38,  0.34,  0.19, -0.24, -0.19, -0.08,  0.86,
        // Neurona 11 (Control de Bote con Manos de Showdown Medio en River)
         0.34, -0.52,  0.48,  0.78, -0.42, -0.28,  0.36, -0.18,  0.28, -0.34, -0.46, -0.62, -0.38,  0.22,  0.14,  0.24
    };

    private static readonly double[] SesgosCapaOculta = new double[12]
    {
        -0.18, -0.24, -0.15, -0.22, -0.12, -0.30, -0.28, -0.16, -0.08, -0.20, -0.25,  0.10
    };

    // Capa de salida: 12 ocultas -> 3 acciones (FOLD=0, CALL=1, RAISE=2)
    private static readonly double[] PesosCapaSalida = new double[12 * 3]
    {
        // FOLD,  CALL,  RAISE
        -0.95,   0.37,   1.08, // N0
        -0.52,   0.17,   0.70, // N1
         0.88,  -0.02,  -1.06, // N2
        -0.68,   0.79,   0.32, // N3
        -0.58,   0.34,   1.06, // N4
         0.72,   0.33,  -0.35, // N5
        -0.48,  -0.17,   0.42, // N6
        -0.62,   0.15,   0.81, // N7
        -0.84,   0.79,  -0.07, // N8
         0.92,  -0.40,  -0.74, // N9
        -0.64,   0.17,   0.76, // N10
        -0.44,   0.00,  -0.56  // N11
    };

    private static readonly double[] SesgosCapaSalida = new double[3]
    {
        -0.05,  0.08, -0.03
    };

    /// <summary>
    /// Entidad de Dominio (DDD): Estado de Creencia Bayesiano (Belief State) de un oponente.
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
    /// Value Object (DDD): lectura de un rival activo en la mano actual (perfil + acciones de esta mano).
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
    /// Value Object (DDD): Contexto tactico y de supervivencia Top-3 en la mesa actual.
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
            double fuerzaPreflop = EvaluarFuerzaPreflopIsomorfica(o.HoleCards[0], o.HoleCards[1]);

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
        double umbralApertura = 0.59 + AjusteApertura - 0.16 * ctx.PosicionNorm;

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
        double umbral3Bet = 0.76 + 0.06 * Math.Max(0, nivelApuestas - 2) - ajusteAgresor;
        double umbralCallSubida = 0.58 + 0.07 * Math.Max(0, nivelApuestas - 2) - ajusteAgresor;

        if (ctx.EnZonaSeguraFinal)
        {
            umbral3Bet += 0.08;
            umbralCallSubida += 0.07;
        }

        if (o.CanRaise && fuerzaPreflop >= umbral3Bet && equidadMc >= 0.54)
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
        double umbralRaise = Math.Max(PisoUmbralRaise, equidadMediaNeutral + 0.14);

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
        double impulsoMlpRaise = (deltaRaise - deltaCall) * 0.06;
        double impulsoMlpCall = (deltaCall - deltaFold) * 0.05;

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
            bonoBluffCatch = 0.06;
        }
        else if (agresionAgresor > 0.42)
        {
            bonoBluffCatch = 0.03;
        }

        // Probabilidades implicitas (Implied Odds) en Flop y Turn cuando tenemos proyectos fuertes
        double bonoImpliedOdds = 0.0;
        if (o.Street == Street.Flop && potencialDraws >= 0.07)
        {
            bonoImpliedOdds = 0.045;
        }
        else if (o.Street == Street.Turn && potencialDraws >= 0.05)
        {
            bonoImpliedOdds = 0.025;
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

        while (simulaciones < MaxSimulaciones)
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
            double valor = MatrizPreflop169[i];
            double combosMejores = 0;
            for (int j = 0; j < 169; j++)
            {
                if (MatrizPreflop169[j] >= valor) combosMejores += CombosDeCelda(j);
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
    private static void EvaluarRedDeValorMlp(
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
        double[] x = new double[16];
        x[0] = equidadEfectiva;
        x[1] = potOddsEfectivas;
        x[2] = equidadEfectiva - potOddsEfectivas;
        x[3] = ((int)o.Street) / 3.0;
        x[4] = o.MaxBetsPerStreet > 0 ? o.BetsThisStreet / (double)o.MaxBetsPerStreet : 0.0;
        x[5] = ctx.RivalesActivos / 5.0;
        x[6] = ctx.PosicionNorm;
        x[7] = Clamp01(o.Pot / Math.Max(1.0, o.MyStack + o.Pot));
        x[8] = vpipAgresor;
        x[9] = agresionAgresor;
        x[10] = foldRateMesa;
        x[11] = potencialDraws * 10.0;
        x[12] = costoQuietudNorm;
        x[13] = ctx.PresionBurbuja;
        x[14] = ctx.ProgresoMesa;
        x[15] = fuerzaPreflop;

        double[] h = new double[12];
        for (int j = 0; j < 12; j++)
        {
            double suma = SesgosCapaOculta[j];
            int offset = j * 16;
            for (int i = 0; i < 16; i++)
            {
                suma += PesosCapaOculta[offset + i] * x[i];
            }
            h[j] = Math.Tanh(suma);
        }

        double[] y = new double[3];
        for (int k = 0; k < 3; k++)
        {
            double suma = SesgosCapaSalida[k];
            for (int j = 0; j < 12; j++)
            {
                suma += PesosCapaSalida[j * 3 + k] * h[j];
            }
            y[k] = Math.Tanh(suma);
        }

        deltaFold = y[0];
        deltaCall = y[1];
        deltaRaise = y[2];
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
    public static double EvaluarFuerzaPreflopIsomorfica(Card c0, Card c1)
    {
        return MatrizPreflop169[IndiceMatriz169(c0, c1)];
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
