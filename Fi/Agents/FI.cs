using System;
using System.Collections.Generic;
using System.Diagnostics;
using AgentsPoker.Core;

/// <summary>
/// FI — Agente autonomo hibrido para Limit Texas Hold'em 6-Max (AgentsPoker SDK v0.4.0).
/// Politica base analitica (pot odds + MDF + ratio farol/valor), mezcla segura acotada por la muestra de cada rival,
/// utilidad de torneo continua (o.Match) y enumeracion exacta en river / turn heads-up. 28 parametros entrenables.
/// </summary>
public sealed class FI : IPokerAgent, IHandObserver
{
    // Presupuesto estricto bajo reloj: corte suave en 175 ms y corte duro en 220 ms (limite 1000 ms en Arena Unity/Mono).
    private const int PresupuestoSimulacionMs = 175;
    private const int CorteDuroMs = 220;
    private const int PresupuestoPreflopMs = 45;
    private const int MaxSimulacionesReloj = 8000;

    // Indices del vector plano de parametros (28): 0..5 curva preflop | 6..27 escalares tacticos.
    private const int PPreflopEscala = 0, PPreflopSesgo = 1, PPreflopCurvatura = 2, PBonusSuited = 3, PBonusPareja = 4, PBonusConectividad = 5;
    private const int PAperturaBase = 6, PAperturaPendientePos = 7, PTresBetBase = 8, PTresBetExtraSubida = 9;
    private const int PCallSubidaBase = 10, PCallSubidaExtraSubida = 11, PEquidadMinTresBet = 12;
    private const int PPisoRaisePostflop = 13, PMargenRaiseNeutral = 14, PBluffCatchManiaco = 15, PBluffCatchAgresivo = 16;
    private const int PImpliedOddsFlop = 17, PImpliedOddsTurn = 18;
    private const int PPesoMdfBase = 19, PRadioExploitMax = 20, PEscalaMuestraConfianza = 21, PFrecuenciaSemiBluffMdf = 22;
    private const int PSensibilidadIcmTopN = 23, PAgresionMesaFinal = 24, PFactorRectaFinal = 25;
    private const int PAmplitudRangoShortHanded = 26, PDefensaCiegasHeadsUp = 27;
    internal const int TotalParametros = 28;

    // Priors de equilibrio 6-Max Limit: centro de la politica base (a donde converge la mezcla segura sin muestra).
    private const double VpipBase = 0.28, PfrBase = 0.15, AgresionBase = 0.32, HonestidadBase = 0.50;
    private const double FarolBase = 0.15, FoldApuestaBase = 0.40, TasaFoldBase = 0.38;

    // Modelo de rangos: peso relativo de las manos fuera del tope preflop y piso de verosimilitud postflop.
    private const double PesoFueraSubida = 0.18, PesoFueraPago = 0.30, PisoConexion = 0.10;

    private const int NumCombos = 1326;
    private const int MaxRivales = 9;
    private const int NivelesConexion = 6;       // 0 aire, 1 proyecto, 2 pareja menor, 3 pareja maxima, 4 sobrepareja, 5 doble pareja o mejor
    private const double SigmaManoBb = 5.0;      // desviacion tipica del stack por mano (BB), para la utilidad de torneo
    private const int ManosRectaFinal = 8;

    private readonly Random _rng = new Random(20261016);

    // Mapa de perfiles de oponentes indexado por PlayerNames[seat] (invariante a rotaciones de asiento).
    private readonly Dictionary<string, PerfilRival> _perfiles = new Dictionary<string, PerfilRival>(StringComparer.Ordinal);

    // Vector de parametros de esta instancia, presupuesto fijo de simulaciones (0 = reloj estandar) y curva preflop cacheada.
    private readonly double[] _p;
    private readonly int _simulacionesFijas;
    private readonly double[] _fuerzaPreflop = new double[169];

    // Buffers preasignados por instancia (cero asignaciones en los bucles calientes de evaluacion).
    private readonly bool[] _cartasUsadas = new bool[Card.DeckSize];
    private readonly int[] _mazoDisponible = new int[Card.DeckSize];
    private readonly int[] _posicionMazo = new int[Card.DeckSize];
    private readonly Card[] _mano = new Card[7]; // 0..1 cartas privadas evaluadas, 2..6 tablero (real o simulado)
    private readonly LecturaRival[] _lecturasActivos = new LecturaRival[MaxRivales];
    private readonly int[] _combosVivos = new int[NumCombos];
    private readonly byte[] _conexionCombo = new byte[NumCombos];
    private readonly int[] _valorCombo = new int[NumCombos];
    private readonly double[] _equidadCombo = new double[NumCombos];
    private readonly int[] _runoutsCombo = new int[NumCombos];
    private readonly double[][] _pesoAcumulado = new double[MaxRivales][];
    private readonly int[] _comboElegido = new int[MaxRivales];
    private readonly double[] _faseMuestreo = new double[MaxRivales];
    private readonly double[] _factorConexion = new double[NivelesConexion];
    private readonly double[] _stackRivales = new double[MaxRivales];
    private readonly double[] _distribucion = new double[MaxRivales + 2];
    private readonly int[] _conteoPalos = new int[4];
    private int _numLecturas, _numCombosVivos, _numDisponibles;
    private double _percentilPropio;

    // Clave de la cache por calle: el tablero y mis cartas no cambian entre decisiones de la misma calle.
    private int _claveMano = -1, _claveBoard = -1, _claveC0 = -1, _claveC1 = -1, _claveUltima = -1;
    private bool _turnEnumerado;
    private long _inicioTicks;

    public FI() : this(ParametrosBase, 0) { }

    internal FI(double[] parametros, int simulacionesFijas = 0)
    {
        _p = parametros ?? ParametrosBase;
        _simulacionesFijas = simulacionesFijas;
        for (int i = 0; i < 169; i++) _fuerzaPreflop[i] = FuerzaPreflop(_p, i);
        for (int r = 0; r < MaxRivales; r++) _pesoAcumulado[r] = new double[NumCombos];
    }

    // <AUTO-PESOS>
    // Region autogenerada por el laboratorio de entrenamiento. No editar a mano.
    internal static readonly double[] ParametrosBase = new double[28]
    {
        1, 0, 1, 0.018, 0.01, 0.045, 0.604, 0.138, 0.626, 0.015, 0.496, 0.003,
        0.649, 0.38, 0.084, 0.033, 0.046, 0.061, 0.033, 0.25, 0.9, 2, 0.3, 0.08,
        0.16, 1.5, 0.06, 0.03
    };
    // </AUTO-PESOS>

    // Tabla preflop FIJA calculada por Monte Carlo (1,000,000 simulaciones por mano canonica = 169,000,000 manos,
    // equidad 1v1 contra mano aleatoria con reparto exacto de empates, SE <= 0.0005). Usada SOLO por el modelo de
    // rangos de los rivales (PercentilPreflop169). Congelada a proposito: el entrenamiento reescribe ParametrosBase,
    // no esta tabla, para evitar deriva del modelo de rivales durante la optimizacion.
    private static readonly double[] TablaRangoRivales = new double[169]
    {
        0.5021, 0.3603, 0.3689, 0.3788, 0.3767, 0.3823, 0.4035, 0.4249, 0.4485, 0.4740, 0.5020, 0.5315, 0.5733,
        0.3227, 0.5365, 0.3870, 0.3978, 0.3954, 0.3999, 0.4094, 0.4331, 0.4570, 0.4823, 0.5111, 0.5409, 0.5819,
        0.3313, 0.3513, 0.5696, 0.4153, 0.4137, 0.4180, 0.4276, 0.4380, 0.4655, 0.4907, 0.5189, 0.5491, 0.5906,
        0.3434, 0.3627, 0.3813, 0.6036, 0.4311, 0.4367, 0.4454, 0.4576, 0.4722, 0.5000, 0.5280, 0.5582, 0.5988,
        0.3407, 0.3609, 0.3807, 0.3993, 0.6329, 0.4529, 0.4626, 0.4732, 0.4898, 0.5063, 0.5368, 0.5662, 0.5996,
        0.3458, 0.3654, 0.3852, 0.4047, 0.4240, 0.6629, 0.4798, 0.4909, 0.5063, 0.5231, 0.5432, 0.5753, 0.6101,
        0.3685, 0.3756, 0.3939, 0.4144, 0.4319, 0.4510, 0.6914, 0.5081, 0.5231, 0.5405, 0.5602, 0.5830, 0.6194,
        0.3909, 0.4006, 0.4068, 0.4267, 0.4447, 0.4630, 0.4807, 0.7206, 0.5406, 0.5571, 0.5764, 0.5995, 0.6281,
        0.4169, 0.4261, 0.4344, 0.4433, 0.4606, 0.4790, 0.4976, 0.5150, 0.7505, 0.5756, 0.5953, 0.6177, 0.6465,
        0.4438, 0.4527, 0.4623, 0.4725, 0.4781, 0.4974, 0.5151, 0.5323, 0.5533, 0.7742, 0.6024, 0.6257, 0.6549,
        0.4730, 0.4818, 0.4914, 0.5017, 0.5095, 0.5178, 0.5362, 0.5533, 0.5734, 0.5810, 0.7989, 0.6341, 0.6621,
        0.5050, 0.5140, 0.5236, 0.5326, 0.5423, 0.5524, 0.5599, 0.5777, 0.5983, 0.6058, 0.6143, 0.8249, 0.6701,
        0.5494, 0.5585, 0.5677, 0.5766, 0.5763, 0.5880, 0.5989, 0.6078, 0.6262, 0.6351, 0.6447, 0.6538, 0.8521
    };

    // Percentil de cada clase (rango fijo del modelo de rivales; no depende del candidato) y tablas de combos.
    // Declarados despues de TablaRangoRivales (los inicializadores static se ejecutan en orden textual).
    private const double EquidadMin = 0.32, EquidadMax = 0.8521;
    private static readonly double[] PercentilPreflop169 = CalcularPercentilesPreflop();
    private static readonly int[] ComboA = new int[NumCombos], ComboB = new int[NumCombos];
    private static readonly double[] PercentilCombo = ConstruirCombos();
    private static readonly double[] PasoCuasiAleatorio = // partes fraccionarias irracionales (sucesion de Kronecker)
        { 0.6180339887, 0.4142135624, 0.7320508076, 0.2360679775, 0.6457513111, 0.3166247904, 0.6055512755, 0.1231056256, 0.3588989435 };

    /// <summary>
    /// Entidad de Dominio: Estado de Creencia Bayesiano (Belief State) de un oponente en la mesa.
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

    /// <summary>Value Object: lectura (ya mezclada con los priors por Safe Decision Blending) de un rival activo.</summary>
    private struct LecturaRival
    {
        public double Vpip, Pfr, Agresion, Honestidad, TasaFarol, FoldAnteApuesta, TasaFold;
        public double Epsilon;
        public bool EsStation;
        public int MuestrasFold;
        public bool PusoFichasPreflop, SubioPreflop, ResubioPreflop;
        public int AgresionesPostflop, PagosPostflop;
    }

    /// <summary>Contexto de torneo derivado de o.Match: presion en [-1 = arriesgar, 1 = proteger] y sub-regimenes.</summary>
    private struct ContextoTorneo
    {
        public int Vivos;
        public double Presion;
        public double Ajuste;
        public double Corto;

        public double Sobre(double factorConservador, double factorAgresivo) => Ajuste * (Ajuste > 0 ? factorConservador : factorAgresivo);
    }

    /// <summary>Contexto de mesa: posicion y tendencias (mezcladas) del agresor.</summary>
    private struct ContextoMesa
    {
        public double PosicionNorm;
        public bool EnPosicion;
        public int Rivales;
        public double VpipAgresor, AgresionAgresor, EpsilonAgresor, TasaFoldMesa;
    }

    public void Initialize(string agentName)
    {
        _perfiles.Clear();
        _claveMano = -1;
    }

    public ActionType GetAction(PlayerObservation o)
    {
        _inicioTicks = Stopwatch.GetTimestamp();
        try
        {
            if (o == null || o.HoleCards == null || o.HoleCards.Count < 2) return ActionType.CALL;
            ContextoTorneo torneo = LeerTorneo(o);
            LeerRivales(o);
            ContextoMesa mesa = LeerMesa(o);
            bool preflop = o.Street == Street.Preflop || o.Board == null || o.Board.Count == 0;
            return preflop ? DecidirPreflop(o, torneo, mesa) : DecidirPostflop(o, torneo, mesa);
        }
        catch
        {
            // Respaldo a prueba de fallos: nunca regalar fold si pasar es gratis.
            return (o != null && o.ToCall == 0) ? ActionType.CALL : ActionType.FOLD;
        }
    }

    // ------------------------------------------------------------------------------------------ contexto de torneo

    /// <summary>
    /// Utilidad de torneo continua: U(x) = P(quedar entre los QualifyingSpots primeros con x BB), con los stacks finales como
    /// paseos aleatorios de HandsRemaining manos. La presion es la prima de riesgo local de U: positiva si conviene proteger
    /// la ventaja sobre el puesto de corte, negativa si conviene arriesgar para alcanzarlo.
    /// </summary>
    private ContextoTorneo LeerTorneo(PlayerObservation o)
    {
        var t = new ContextoTorneo { Vivos = 1 };
        double bb = Math.Max(1, o.BigBlind);
        int rivales = 0;
        int asientos = o.Players != null ? o.Players.Count : 0;
        for (int i = 0; i < asientos; i++)
        {
            PublicPlayerState ps = o.Players[i];
            if (ps == null || ps.Seat == o.Seat) continue;
            int total = ps.Stack + ps.CommittedThisHand;
            if (total <= 0 && !ps.IsInHand) continue;
            t.Vivos++;
            if (rivales < MaxRivales) _stackRivales[rivales++] = total / bb;
        }
        if (rivales == 0) return t;

        MatchInfo m = o.Match;
        bool esFinal = m != null && m.IsFinalTable;
        int cupos = esFinal ? 1 : (m != null && m.QualifyingSpots > 0 ? m.QualifyingSpots : 3);
        cupos = Math.Max(1, Math.Min(cupos, rivales));
        int manos = Math.Max(1, m != null && m.HasHandLimit ? m.HandsRemaining : 31 - o.HandNumber);

        double x = (o.MyStack + o.MyCommittedThisHand) / bb;
        double sigma = SigmaManoBb * Math.Sqrt(2.0 * manos);
        double delta = Math.Max(6.0, 0.5 * o.Pot / bb);
        double u0 = UtilidadPuesto(x, rivales, cupos, sigma);
        double uBaja = UtilidadPuesto(x - delta, rivales, cupos, sigma);
        double uAlta = UtilidadPuesto(x + delta, rivales, cupos, sigma);
        double recorrido = uAlta - uBaja;
        t.Presion = recorrido < 1e-4 ? (u0 > 0.5 ? 1.0 : -1.0) : Clamp(2.0 * (u0 - uBaja) / recorrido - 1.0, -1.0, 1.0);

        double rampa = manos <= ManosRectaFinal ? (ManosRectaFinal + 1 - manos) / (double)ManosRectaFinal : 0.0;
        double sensibilidad = esFinal ? _p[PAgresionMesaFinal] : _p[PSensibilidadIcmTopN];
        t.Ajuste = sensibilidad * t.Presion * (1.0 + _p[PFactorRectaFinal] * rampa);
        t.Corto = t.Vivos <= 2 ? 1.0 : (t.Vivos == 3 ? 0.6 : 0.0);
        return t;
    }

    /// <summary>P(menos de 'cupos' rivales terminan por encima de x): Poisson-binomial con aproximacion logistica de la normal.</summary>
    private double UtilidadPuesto(double x, int rivales, int cupos, double sigma)
    {
        for (int k = 0; k <= rivales; k++) _distribucion[k] = 0.0;
        _distribucion[0] = 1.0;
        for (int j = 0; j < rivales; j++)
        {
            double arriba = 1.0 / (1.0 + Math.Exp(-1.702 * (_stackRivales[j] - x) / sigma));
            for (int k = j + 1; k >= 1; k--) _distribucion[k] = _distribucion[k] * (1.0 - arriba) + _distribucion[k - 1] * arriba;
            _distribucion[0] *= 1.0 - arriba;
        }
        double u = 0.0;
        for (int k = 0; k < cupos; k++) u += _distribucion[k];
        return u;
    }

    // ------------------------------------------------------------------------------------------ lecturas de rivales

    /// <summary>Radio explotativo: 0 sin muestra y RadioExploitMax con muestra grande (nunca se abandona del todo la base).</summary>
    private double Epsilon(int manosObservadas) =>
        _p[PRadioExploitMax] * manosObservadas / (manosObservadas + Math.Max(0.1, _p[PEscalaMuestraConfianza]));

    private static double Mezclar(double baseGto, double observado, double epsilon) => baseGto + epsilon * (observado - baseGto);

    /// <summary>Llena _lecturasActivos con los rivales que siguen en la mano (politica base + mezcla segura de su perfil).</summary>
    private void LeerRivales(PlayerObservation o)
    {
        _numLecturas = 0;
        if (o.Players == null) return;
        for (int i = 0; i < o.Players.Count && _numLecturas < MaxRivales; i++)
        {
            PublicPlayerState ps = o.Players[i];
            if (ps == null || ps.Seat == o.Seat || !ps.IsActive) continue;
            var l = new LecturaRival
            {
                Vpip = VpipBase, Pfr = PfrBase, Agresion = AgresionBase, Honestidad = HonestidadBase,
                TasaFarol = FarolBase, FoldAnteApuesta = FoldApuestaBase, TasaFold = TasaFoldBase
            };
            if (!string.IsNullOrEmpty(ps.Name) && _perfiles.TryGetValue(ps.Name, out PerfilRival perfil)) AplicarPerfil(ref l, perfil);
            AplicarHistorial(ref l, o, ps.Seat);
            _lecturasActivos[_numLecturas++] = l;
        }
    }

    private void AplicarPerfil(ref LecturaRival l, PerfilRival p)
    {
        double e = Epsilon(p.ManosObservadas);
        l.Epsilon = e;
        l.Vpip = Mezclar(VpipBase, p.Vpip, e);
        l.Pfr = Mezclar(PfrBase, p.Pfr, e);
        l.Agresion = Mezclar(AgresionBase, p.Agresion, e);
        l.Honestidad = Mezclar(HonestidadBase, p.Honestidad, e);
        l.TasaFarol = Mezclar(FarolBase, p.TasaFarol, e);
        l.FoldAnteApuesta = Mezclar(FoldApuestaBase, p.FoldAnteApuesta, e);
        l.TasaFold = Mezclar(TasaFoldBase, p.TasaFold, e);
        l.EsStation = p.EsCallingStation;
        l.MuestrasFold = p.EnfrentoApuestaPostflop;
    }

    private static void AplicarHistorial(ref LecturaRival l, PlayerObservation o, int asiento)
    {
        if (o.ActionHistory == null) return;
        int subidas = 0;
        for (int k = 0; k < o.ActionHistory.Count; k++)
        {
            ActionRecord a = o.ActionHistory[k];
            bool agresiva = a.Kind == ActionKind.Bet || a.Kind == ActionKind.Raise;
            bool preflop = a.Street == Street.Preflop;
            if (preflop && agresiva) subidas++;
            if (a.Seat != asiento) continue;
            if (preflop)
            {
                if (a.Kind == ActionKind.Call || agresiva) l.PusoFichasPreflop = true;
                if (agresiva) { l.SubioPreflop = true; if (subidas >= 2) l.ResubioPreflop = true; }
            }
            else if (agresiva) l.AgresionesPostflop++;
            else if (a.Kind == ActionKind.Call) l.PagosPostflop++;
        }
    }

    private ContextoMesa LeerMesa(PlayerObservation o)
    {
        int asientos = o.Players != null ? o.Players.Count : 0;
        int n = Math.Max(2, asientos);
        var c = new ContextoMesa
        {
            PosicionNorm = o.Seat == o.ButtonSeat ? 1.0 : Clamp01(((o.Seat - o.ButtonSeat + n) % n) / (double)Math.Max(1, n - 1)),
            EnPosicion = o.Seat == o.ButtonSeat || SoyUltimoEnActuar(o, asientos),
            Rivales = Math.Max(1, o.ActivePlayerCount - 1),
            VpipAgresor = VpipBase, AgresionAgresor = AgresionBase, TasaFoldMesa = TasaFoldBase,
        };

        double sumaFold = 0.0;
        for (int i = 0; i < _numLecturas; i++) sumaFold += _lecturasActivos[i].TasaFold;
        if (_numLecturas > 0) c.TasaFoldMesa = sumaFold / _numLecturas;

        string agresor = UltimoAgresor(o);
        if (agresor != null)
        {
            if (!_perfiles.TryGetValue(agresor, out PerfilRival p)) return c;
            c.EpsilonAgresor = Epsilon(p.ManosObservadas);
            c.VpipAgresor = Mezclar(VpipBase, p.Vpip, c.EpsilonAgresor);
            c.AgresionAgresor = Mezclar(AgresionBase, p.Agresion, c.EpsilonAgresor);
        }
        else if (_numLecturas > 0)
        {
            c.VpipAgresor = _lecturasActivos[_numLecturas - 1].Vpip;
            c.AgresionAgresor = _lecturasActivos[_numLecturas - 1].Agresion;
            c.EpsilonAgresor = _lecturasActivos[_numLecturas - 1].Epsilon;
        }
        return c;
    }

    private static bool SoyUltimoEnActuar(PlayerObservation o, int asientos)
    {
        if (asientos == 0) return false;
        int miOrden = (o.Seat - o.ButtonSeat + asientos) % asientos;
        for (int i = 0; i < asientos; i++)
        {
            PublicPlayerState ps = o.Players[i];
            if (ps == null || ps.Seat == o.Seat || !ps.IsActive) continue;
            int orden = ps.Seat == o.ButtonSeat ? asientos : (ps.Seat - o.ButtonSeat + asientos) % asientos;
            if (orden > miOrden) return false;
        }
        return true;
    }

    private static string UltimoAgresor(PlayerObservation o)
    {
        if (o.ActionHistory == null) return null;
        for (int i = o.ActionHistory.Count - 1; i >= 0; i--)
        {
            ActionRecord a = o.ActionHistory[i];
            if (a.Seat != o.Seat && (a.Kind == ActionKind.Bet || a.Kind == ActionKind.Raise))
                return string.IsNullOrEmpty(a.PlayerName) ? null : a.PlayerName;
        }
        return null;
    }

    // ------------------------------------------------------------------------------------------ decision preflop

    private ActionType DecidirPreflop(PlayerObservation o, in ContextoTorneo t, in ContextoMesa m)
    {
        double fuerza = _fuerzaPreflop[IndiceMatriz169(o.HoleCards[0], o.HoleCards[1])];
        double amplitud = _p[PAmplitudRangoShortHanded] * t.Corto;

        if (o.BetsThisStreet <= 1)
        {
            double umbralApertura = _p[PAperturaBase] - _p[PAperturaPendientePos] * m.PosicionNorm - amplitud + t.Sobre(0.55, 0.35);
            if (m.TasaFoldMesa > 0.45 && m.PosicionNorm >= 0.60) umbralApertura -= 0.026;
            if (o.CanRaise && fuerza >= umbralApertura) return ActionType.RAISE;
            if (o.ToCall == 0) return ActionType.CALL;
            if (o.ToCall > o.SmallBlind) return ActionType.FOLD;
            return CompletarCiega(o, t, m, fuerza) ? ActionType.CALL : ActionType.FOLD;
        }

        double equidad = EstimarEquidad(o, m.Rivales, PresupuestoPreflopMs);
        int extra = Math.Max(0, o.BetsThisStreet - 2);
        double ajusteAgresor = (m.VpipAgresor - VpipBase) * 0.117 + (m.AgresionAgresor - 0.35) * 0.064;
        double umbral3Bet = _p[PTresBetBase] + _p[PTresBetExtraSubida] * extra - ajusteAgresor - 0.5 * amplitud + t.Sobre(0.60, 0.30);
        double umbralCall = _p[PCallSubidaBase] + _p[PCallSubidaExtraSubida] * extra - ajusteAgresor - amplitud + t.Sobre(0.55, 0.20);

        if (o.CanRaise && fuerza >= umbral3Bet && equidad >= _p[PEquidadMinTresBet] - amplitud) return ActionType.RAISE;
        if (o.ToCall == 0) return ActionType.CALL;

        double bono = (m.EnPosicion || o.Seat == o.BigBlindSeat) ? 0.016 : -0.011;
        if (o.Seat == o.BigBlindSeat && m.Rivales == 1) bono += _p[PDefensaCiegasHeadsUp] * (t.Vivos == 2 ? 1.0 : 0.5);
        return fuerza + bono >= umbralCall && equidad + 0.03 >= o.PotOdds ? ActionType.CALL : ActionType.FOLD;
    }

    /// <summary>Completar por media ciega (o menos) cuando nadie subio: basta con superar las pot odds con margen.</summary>
    private bool CompletarCiega(PlayerObservation o, in ContextoTorneo t, in ContextoMesa m, double fuerza)
    {
        double equidad = EstimarEquidad(o, m.Rivales, PresupuestoPreflopMs);
        if (equidad >= o.PotOdds + 0.06) return true;
        double combinada = 0.62 * (0.45 + 1.9 * (fuerza - 0.5)) + 0.38 * equidad;
        return o.Seat == o.SmallBlindSeat && t.Presion < 0.6 && combinada >= o.PotOdds + 0.04;
    }

    // ------------------------------------------------------------------------------------------ decision postflop

    private ActionType DecidirPostflop(PlayerObservation o, in ContextoTorneo t, in ContextoMesa m)
    {
        double proyectos = PotencialProyectos(o);
        double factorEqr = m.EnPosicion ? 1.04 : Math.Max(0.89, 0.96 - 0.025 * Math.Max(0, m.Rivales - 1));
        double equidad = Clamp01(EstimarEquidad(o, m.Rivales, PresupuestoSimulacionMs) * factorEqr + proyectos);

        bool contraManiaco = m.AgresionAgresor > 0.54;
        double umbralRaise = Math.Max(_p[PPisoRaisePostflop], 1.0 / (m.Rivales + 1.0) + _p[PMargenRaiseNeutral]);
        if (m.VpipAgresor > 0.45 && m.AgresionAgresor < 0.28) umbralRaise -= 0.03;
        if (contraManiaco && o.BetsThisStreet >= 2) umbralRaise += 0.05;
        umbralRaise += t.Sobre(1.10, 0.60) - 0.5 * _p[PAmplitudRangoShortHanded] * t.Corto;

        if (!o.IsFacingBet && o.CanRaise)
        {
            if (equidad >= umbralRaise) return ActionType.RAISE;
            return ConvieneFarolear(o, t, m, equidad, proyectos) ? ActionType.RAISE : ActionType.CALL;
        }
        if (o.CanRaise && equidad >= umbralRaise + 0.05 * o.BetsThisStreet) return ActionType.RAISE;
        if (o.ToCall == 0) return ActionType.CALL;

        double bono = contraManiaco ? _p[PBluffCatchManiaco] : (m.AgresionAgresor > 0.42 ? _p[PBluffCatchAgresivo] : 0.0);
        if (o.Street == Street.Flop && proyectos >= 0.07) bono += _p[PImpliedOddsFlop];
        else if (o.Street == Street.Turn && proyectos >= 0.05) bono += _p[PImpliedOddsTurn];
        bono += BonoMdf(o, m, proyectos) - t.Sobre(0.45, 0.25);
        return equidad + bono >= PotOddsEfectivas(o, m) ? ActionType.CALL : ActionType.FOLD;
    }

    /// <summary>Pot odds incluyendo el sobrecosto esperado de una guerra de subidas contra un agresor activo.</summary>
    private static double PotOddsEfectivas(PlayerObservation o, in ContextoMesa m)
    {
        int restantes = Math.Max(0, o.MaxBetsPerStreet - o.BetsThisStreet);
        double probGuerra = Clamp01((m.AgresionAgresor - 0.22) * 0.65 * Math.Min(2, m.Rivales));
        double costo = o.ToCall + o.BetSize * 0.35 * probGuerra * Math.Min(2, restantes);
        double bote = o.Pot + costo;
        return bote <= 0.0 ? 0.0 : Clamp01(costo / bote);
    }

    /// <summary>
    /// Defensa minima (MDF = bote / (bote + apuesta)) repartida entre los defensores: suma equidad a la parte alta de mi rango
    /// y la resta a la parte baja. Se apaga a medida que la muestra del agresor permite explotarlo.
    /// </summary>
    private double BonoMdf(PlayerObservation o, in ContextoMesa m, double proyectos)
    {
        double bote = Math.Max(1, o.Pot);
        double mdf = Clamp01((bote - o.ToCall) / bote);
        double mdfIndividual = 1.0 - Math.Pow(1.0 - mdf, 1.0 / Math.Max(1, m.Rivales));
        double ventaja = Clamp01(_percentilPropio + 2.0 * proyectos) - (1.0 - mdfIndividual);
        return _p[PPesoMdfBase] * (1.0 - m.EpsilonAgresor) * 0.12 * Clamp(2.0 * ventaja, -1.0, 1.0);
    }

    /// <summary>
    /// Apuesta sin valor: explotativa si el fold equity medido la paga con margen; si no, mezcla GTO (ratio farol/valor
    /// B / (Pot + 2B)) con proyectos o con la parte baja del rango, siempre que el EV estimado no sea negativo.
    /// </summary>
    private bool ConvieneFarolear(PlayerObservation o, in ContextoTorneo t, in ContextoMesa m, double equidad, double proyectos)
    {
        if (m.Rivales > 2 || _numLecturas == 0 || t.Presion >= 0.9) return false;
        double pFold = 1.0;
        bool muestraSuficiente = true;
        for (int i = 0; i < _numLecturas; i++)
        {
            if (_lecturasActivos[i].EsStation) return false;
            if (_lecturasActivos[i].MuestrasFold < 3) muestraSuficiente = false;
            pFold *= _lecturasActivos[i].FoldAnteApuesta * 0.90;
        }
        double evApostar = pFold * o.Pot + (1.0 - pFold) * (equidad * (o.Pot + 2.0 * o.BetSize) - o.BetSize);
        double ganancia = evApostar - equidad * o.Pot;
        if (muestraSuficiente && ganancia > 0.25 * o.BigBlind) return true;
        if (ganancia <= 0.0) return false;

        double alfa = o.BetSize / (double)Math.Max(1, o.Pot + 2 * o.BetSize);
        double candidata = o.Street == Street.River
            ? Clamp01((0.30 - _percentilPropio) / 0.30) * 4.0 * alfa
            : Clamp01(proyectos / 0.05);
        return _rng.NextDouble() < _p[PFrecuenciaSemiBluffMdf] * Clamp01(candidata);
    }

    /// <summary>Equidad latente de proyectos de color y escalera (flop y turn), con tope 0.09.</summary>
    private double PotencialProyectos(PlayerObservation o)
    {
        int cartas = o.Board.Count;
        if (cartas < 3 || cartas >= 5) return 0.0;
        bool flop = cartas == 3;
        for (int i = 0; i < 4; i++) _conteoPalos[i] = 0;
        Card c0 = o.HoleCards[0], c1 = o.HoleCards[1];
        _conteoPalos[(int)c0.Suit]++;
        _conteoPalos[(int)c1.Suit]++;
        int mascara = (1 << c0.Rank) | (1 << c1.Rank);
        for (int i = 0; i < cartas; i++)
        {
            _conteoPalos[(int)o.Board[i].Suit]++;
            mascara |= 1 << o.Board[i].Rank;
        }
        if ((mascara & (1 << 14)) != 0) mascara |= 1 << 1;

        double potencial = 0.0;
        int palo = Math.Max(_conteoPalos[(int)c0.Suit], _conteoPalos[(int)c1.Suit]);
        if (palo == 4) potencial += flop ? 0.045 : 0.025;
        else if (palo == 3 && flop) potencial += 0.028;

        int maxVentana = 0;
        for (int ini = 1; ini <= 10; ini++) maxVentana = Math.Max(maxVentana, ContarBits((mascara >> ini) & 31));
        if (maxVentana == 4) potencial += flop ? 0.032 : 0.018;
        else if (maxVentana == 3 && flop && Math.Abs(c0.Rank - c1.Rank) <= 4) potencial += 0.016;
        return Math.Min(0.09, potencial);
    }

    /// <summary>
    /// Actualizacion Bayesiana del Estado de Creencia al finalizar cada mano (IHandObserver.OnHandEnd).
    /// Se ejecuta en O(acciones + asientos) (< 0.1 ms).
    /// </summary>
    public void OnHandEnd(HandSummary s)
    {
        try
        {
            if (s?.PlayerNames == null) return;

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

                    if (seat == s.MySeat || a.Kind == ActionKind.SmallBlind || a.Kind == ActionKind.BigBlind) continue;

                    string nombreActor = s.PlayerNames[seat];
                    if (string.IsNullOrEmpty(nombreActor)) continue;
                    PerfilRival pActor = ObtenerOCrearPerfil(nombreActor);

                    pActor.AccionesTotales++;
                    if (agresiva) pActor.ApuestasSubidas++;
                    else if (a.Kind == ActionKind.Fold) pActor.FoldsObservados++;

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
        catch { }
    }

    // ------------------------------------------------------------------------------------------ motor de equidad

    /// <summary>Equidad contra los rangos ponderados: exacta en river y turn heads-up; muestreo ponderado directo en el resto.</summary>
    private double EstimarEquidad(PlayerObservation o, int rivales, int limiteMs)
    {
        int cartasBoard = o.Board != null ? o.Board.Count : 0;
        PrepararCalle(o, cartasBoard);
        int r = Math.Max(1, Math.Min(rivales, MaxRivales));
        for (int i = 0; i < r; i++) PonderarRango(i, cartasBoard);
        if (cartasBoard >= 5) return EquidadRiver(r);
        if (cartasBoard == 4 && r == 1) return EquidadTurnHeadsUp(o);
        return EquidadMuestreo(o, r, cartasBoard, limiteMs);
    }

    /// <summary>Combos vivos, valor y conexion de cada uno con el tablero (una sola vez por calle).</summary>
    private void PrepararCalle(PlayerObservation o, int cartasBoard)
    {
        Card c0 = o.HoleCards[0], c1 = o.HoleCards[1];
        int ultima = cartasBoard > 0 ? o.Board[cartasBoard - 1].Index : -1;
        if (_claveMano == o.HandNumber && _claveBoard == cartasBoard && _claveC0 == c0.Index && _claveC1 == c1.Index && _claveUltima == ultima) return;

        _claveMano = -1; // la cache solo queda valida si la preparacion termina
        _turnEnumerado = false;
        for (int i = 0; i < Card.DeckSize; i++) _cartasUsadas[i] = false;
        _cartasUsadas[c0.Index] = true;
        _cartasUsadas[c1.Index] = true;
        for (int i = 0; i < cartasBoard; i++)
        {
            _mano[2 + i] = o.Board[i];
            _cartasUsadas[o.Board[i].Index] = true;
        }
        _numDisponibles = 0;
        for (int i = 0; i < Card.DeckSize; i++)
        {
            if (_cartasUsadas[i]) continue;
            _posicionMazo[i] = _numDisponibles;
            _mazoDisponible[_numDisponibles++] = i;
        }
        _numCombosVivos = 0;
        for (int k = 0; k < NumCombos; k++)
            if (!_cartasUsadas[ComboA[k]] && !_cartasUsadas[ComboB[k]]) _combosVivos[_numCombosVivos++] = k;

        if (cartasBoard >= 3) EvaluarCombos(c0, c1, cartasBoard);
        _claveMano = o.HandNumber; _claveBoard = cartasBoard; _claveC0 = c0.Index; _claveC1 = c1.Index; _claveUltima = ultima;
    }

    /// <summary>Valor y conexion de cada combo vivo con el tablero, y mi percentil dentro de un rango propio neutral.</summary>
    private void EvaluarCombos(Card c0, Card c1, int cartasBoard)
    {
        int miValor = Evaluar(c0, c1, cartasBoard);
        int maxBoard = 0, parejasBoard = 0, mascaraBoard = 0;
        for (int i = 0; i < cartasBoard; i++)
        {
            int rango = _mano[2 + i].Rank;
            if (rango > maxBoard) maxBoard = rango;
            if ((mascaraBoard & (1 << rango)) != 0) parejasBoard++;
            mascaraBoard |= 1 << rango;
        }
        double debajo = 0.0, total = 0.0;
        for (int v = 0; v < _numCombosVivos; v++)
        {
            int k = _combosVivos[v];
            Card a = new Card(ComboA[k]), b = new Card(ComboB[k]);
            int valor = Evaluar(a, b, cartasBoard);
            _valorCombo[k] = valor;
            _conexionCombo[k] = (byte)NivelConexion(a, b, valor, cartasBoard, maxBoard, parejasBoard, mascaraBoard);
            double peso = PercentilCombo[k] <= 0.5 ? 1.0 : 0.35;
            total += peso;
            if (valor < miValor) debajo += peso; else if (valor == miValor) debajo += 0.5 * peso;
        }
        _percentilPropio = total > 0 ? debajo / total : 0.5;
    }

    private int NivelConexion(Card a, Card b, int valor, int cartasBoard, int maxBoard, int parejasBoard, int mascaraBoard)
    {
        bool pa = (mascaraBoard & (1 << a.Rank)) != 0, pb = (mascaraBoard & (1 << b.Rank)) != 0;
        bool parejaMano = a.Rank == b.Rank;
        HandCategory cat = HandEvaluator.GetCategory(valor);
        if (cat >= HandCategory.TwoPair && (parejasBoard == 0 || parejaMano || pa || pb || cat >= HandCategory.Straight)) return 5;
        if (parejaMano && a.Rank > maxBoard) return 4;
        if (pa || pb) return Math.Max(pa ? a.Rank : 0, pb ? b.Rank : 0) == maxBoard ? 3 : 2;
        if (parejaMano) return 2;
        return cartasBoard < 5 && TieneProyecto(a, b, cartasBoard, mascaraBoard) ? 1 : 0;
    }

    private bool TieneProyecto(Card a, Card b, int cartasBoard, int mascaraBoard)
    {
        int sa = 0, sb = 0;
        for (int i = 0; i < cartasBoard; i++)
        {
            if (_mano[2 + i].Suit == a.Suit) sa++;
            if (_mano[2 + i].Suit == b.Suit) sb++;
        }
        if ((a.Suit == b.Suit && sa >= 2) || sa >= 3 || sb >= 3) return true;
        int propias = (1 << a.Rank) | (1 << b.Rank);
        int mascara = mascaraBoard | propias;
        if ((mascara & (1 << 14)) != 0) mascara |= 1 << 1;
        if ((propias & (1 << 14)) != 0) propias |= 1 << 1;
        for (int ini = 1; ini <= 10; ini++)
            if (((propias >> ini) & 31) != 0 && ContarBits((mascara >> ini) & 31) >= 4) return true;
        return false;
    }

    /// <summary>Pesos acumulados del rango del rival r: percentil preflop (TablaRangoRivales) x verosimilitud de sus acciones postflop.</summary>
    private void PonderarRango(int r, int cartasBoard)
    {
        LecturaRival l = r < _numLecturas ? _lecturasActivos[r] : new LecturaRival { Vpip = VpipBase, Pfr = PfrBase, Agresion = AgresionBase };
        double tope = 1.0, pesoFuera = 1.0;
        if (l.SubioPreflop)
        {
            double estrechar = l.ResubioPreflop ? Clamp(0.45 + 0.6 * l.Agresion, 0.45, 1.0) : 1.0;
            tope = Clamp(l.Pfr * 1.15 * estrechar, 0.06, 0.60);
            pesoFuera = PesoFueraSubida;
        }
        else if (l.PusoFichasPreflop)
        {
            tope = Clamp(l.Vpip * 1.10, 0.15, 0.95);
            pesoFuera = PesoFueraPago;
        }
        bool postflop = cartasBoard >= 3 && CalcularFactoresConexion(l);
        double[] acumulado = _pesoAcumulado[r];
        double suma = 0.0;
        for (int v = 0; v < _numCombosVivos; v++)
        {
            int k = _combosVivos[v];
            double peso = PercentilCombo[k] > tope ? pesoFuera : 1.0;
            if (postflop) peso *= _factorConexion[_conexionCombo[k]];
            suma += peso;
            acumulado[v] = suma;
        }
    }

    /// <summary>Verosimilitud de las acciones postflop del rival por nivel de conexion. Devuelve false si no informan.</summary>
    private bool CalcularFactoresConexion(in LecturaRival l)
    {
        bool agrede = l.AgresionesPostflop > 0 && l.Agresion < 0.60;
        bool paga = !agrede && l.PagosPostflop > 0 && !l.EsStation;
        if (!agrede && !paga) return false;
        for (int n = 0; n < NivelesConexion; n++)
        {
            double f;
            if (agrede)
            {
                f = n == 5 ? 1.0
                  : n >= 2 ? Clamp(1.15 - 0.6 * l.Honestidad, 0.45, 1.0)
                  : n == 1 ? 0.55
                  : Clamp(0.10 + 0.9 * l.TasaFarol, 0.08, 0.6);
                if (l.AgresionesPostflop >= 2) f *= f;
            }
            else f = n >= 1 ? 1.0 : 0.45;
            _factorConexion[n] = PisoConexion + (1.0 - PisoConexion) * f;
        }
        return true;
    }

    /// <summary>
    /// River: enumeracion exacta del rango ponderado de cada rival (0 varianza). Con un rival es la equidad exacta; con varios se
    /// combinan las probabilidades marginales (reparto exacto de empates, sin remocion de cartas entre rivales).
    /// </summary>
    private double EquidadRiver(int rivales)
    {
        int miValor = Evaluar(new Card(_claveC0), new Card(_claveC1), 5);
        for (int k = 0; k <= rivales; k++) _distribucion[k] = 0.0;
        _distribucion[0] = 1.0; // _distribucion[k] = P(nadie me supera y k empatan)
        for (int r = 0; r < rivales; r++)
        {
            double[] acumulado = _pesoAcumulado[r];
            double previo = 0.0, gano = 0.0, empato = 0.0;
            for (int v = 0; v < _numCombosVivos; v++)
            {
                double peso = acumulado[v] - previo;
                previo = acumulado[v];
                int valor = _valorCombo[_combosVivos[v]];
                if (valor < miValor) gano += peso; else if (valor == miValor) empato += peso;
            }
            if (previo <= 0.0) continue;
            gano /= previo;
            empato /= previo;
            for (int k = r + 1; k >= 1; k--) _distribucion[k] = _distribucion[k] * gano + _distribucion[k - 1] * empato;
            _distribucion[0] *= gano;
        }
        double equidad = 0.0;
        for (int k = 0; k <= rivales; k++) equidad += _distribucion[k] / (1 + k);
        return equidad;
    }

    /// <summary>Turn heads-up: enumeracion de los 46 rivers contra todos los combos vivos (una vez por calle; pesos en cada decision).</summary>
    private double EquidadTurnHeadsUp(PlayerObservation o)
    {
        if (!_turnEnumerado) EnumerarTurn(o.HoleCards[0], o.HoleCards[1]);
        double[] acumulado = _pesoAcumulado[0];
        double previo = 0.0, suma = 0.0, total = 0.0;
        for (int v = 0; v < _numCombosVivos; v++)
        {
            double peso = acumulado[v] - previo;
            previo = acumulado[v];
            int k = _combosVivos[v];
            if (_runoutsCombo[k] == 0) continue;
            suma += peso * _equidadCombo[k] / _runoutsCombo[k];
            total += peso;
        }
        return total > 0.0 ? suma / total : 0.5;
    }

    private void EnumerarTurn(Card c0, Card c1)
    {
        for (int v = 0; v < _numCombosVivos; v++)
        {
            _equidadCombo[_combosVivos[v]] = 0.0;
            _runoutsCombo[_combosVivos[v]] = 0;
        }
        // Salto coprimo con 46: si el reloj corta, los rivers ya vistos son una muestra sistematica del mazo.
        for (int i = 0; i < _numDisponibles; i++)
        {
            if (i > 0 && TiempoAgotado(PresupuestoSimulacionMs)) break;
            int carta = _mazoDisponible[(i * 17) % _numDisponibles];
            _mano[6] = new Card(carta);
            int miValor = Evaluar(c0, c1, 5);
            for (int v = 0; v < _numCombosVivos; v++)
            {
                int k = _combosVivos[v];
                int a = ComboA[k], b = ComboB[k];
                if (a == carta || b == carta) continue;
                int valor = Evaluar(new Card(a), new Card(b), 5);
                if (valor < miValor) _equidadCombo[k] += 1.0; else if (valor == miValor) _equidadCombo[k] += 0.5;
                _runoutsCombo[k]++;
            }
        }
        _turnEnumerado = true;
    }

    /// <summary>
    /// Monte Carlo con muestreo ponderado directo: cada rival toma un combo por inversion de su distribucion acumulada con una
    /// sucesion cuasi-aleatoria (sin rejection sampling; un choque de cartas avanza al siguiente combo libre) y el tablero sale
    /// del mazo restante.
    /// </summary>
    private double EquidadMuestreo(PlayerObservation o, int rivales, int cartasBoard, int limiteMs)
    {
        Card c0 = o.HoleCards[0], c1 = o.HoleCards[1];
        int faltan = 5 - cartasBoard;
        int maxSims = _simulacionesFijas > 0
            ? (limiteMs < PresupuestoSimulacionMs ? Math.Max(60, _simulacionesFijas / 2) : _simulacionesFijas)
            : MaxSimulacionesReloj;
        for (int r = 0; r < rivales; r++) _faseMuestreo[r] = _rng.NextDouble();

        double puntos = 0.0;
        int sims = 0;
        while (sims < maxSims)
        {
            if ((sims & 31) == 0 && sims > 0 && TiempoAgotado(sims >= 256 ? limiteMs : CorteDuroMs)) break;
            int libres = _numDisponibles;
            for (int r = 0; r < rivales; r++)
            {
                double u = _faseMuestreo[r] + PasoCuasiAleatorio[r];
                if (u >= 1.0) u -= 1.0;
                _faseMuestreo[r] = u;
                int k = ElegirCombo(r, u, libres);
                _comboElegido[r] = k;
                RetirarDelMazo(ComboA[k], --libres);
                RetirarDelMazo(ComboB[k], --libres);
            }
            for (int k = 0; k < faltan; k++)
            {
                int carta = _mazoDisponible[_rng.Next(libres)];
                RetirarDelMazo(carta, --libres);
                _mano[2 + cartasBoard + k] = new Card(carta);
            }
            puntos += PuntosSimulacion(c0, c1, rivales);
            sims++;
        }
        return sims == 0 ? 0.5 : puntos / sims;
    }

    private double PuntosSimulacion(Card c0, Card c1, int rivales)
    {
        int miValor = Evaluar(c0, c1, 5);
        int empates = 0;
        for (int r = 0; r < rivales; r++)
        {
            int k = _comboElegido[r];
            int valor = Evaluar(new Card(ComboA[k]), new Card(ComboB[k]), 5);
            if (valor > miValor) return 0.0;
            if (valor == miValor) empates++;
        }
        return 1.0 / (1 + empates);
    }

    /// <summary>Inversion de la distribucion acumulada (busqueda binaria). Las cartas fuera de las 'libres' primeras ya salieron.</summary>
    private int ElegirCombo(int rival, double u, int libres)
    {
        double[] acumulado = _pesoAcumulado[rival];
        double objetivo = u * acumulado[_numCombosVivos - 1];
        int lo = 0, hi = _numCombosVivos - 1;
        while (lo < hi)
        {
            int medio = (lo + hi) >> 1;
            if (acumulado[medio] > objetivo) hi = medio; else lo = medio + 1;
        }
        for (int paso = 0; paso < _numCombosVivos; paso++)
        {
            int k = _combosVivos[lo];
            if (_posicionMazo[ComboA[k]] < libres && _posicionMazo[ComboB[k]] < libres) return k;
            if (++lo == _numCombosVivos) lo = 0;
        }
        return _combosVivos[lo];
    }

    private void RetirarDelMazo(int carta, int ultimo)
    {
        int pos = _posicionMazo[carta], otra = _mazoDisponible[ultimo];
        _mazoDisponible[pos] = otra; _posicionMazo[otra] = pos;
        _mazoDisponible[ultimo] = carta; _posicionMazo[carta] = ultimo;
    }

    /// <summary>Valor oficial (HandEvaluator del motor) de dos cartas privadas con las primeras cartasBoard del tablero, sin asignar memoria.</summary>
    private int Evaluar(Card a, Card b, int cartasBoard)
    {
        _mano[0] = a;
        _mano[1] = b;
        return HandEvaluator.EvaluateSpan(new ReadOnlySpan<Card>(_mano, 0, cartasBoard + 2));
    }

    private bool TiempoAgotado(int limiteMs) =>
        _simulacionesFijas == 0 && (Stopwatch.GetTimestamp() - _inicioTicks) * 1000.0 / Stopwatch.Frequency >= limiteMs;

    // ------------------------------------------------------------------------------------------ tablas y utilidades

    public static double EvaluarFuerzaPreflopIsomorfica(Card c0, Card c1) => FuerzaPreflop(ParametrosBase, IndiceMatriz169(c0, c1));

    /// <summary>Fuerza preflop de una clase: transformacion suave de su equidad 1v1 (TablaRangoRivales) con 6 hiperparametros.</summary>
    private static double FuerzaPreflop(double[] p, int indice)
    {
        int fila = indice / 13, columna = indice % 13;
        double t = Clamp01((TablaRangoRivales[indice] - EquidadMin) / (EquidadMax - EquidadMin));
        double curva = EquidadMin + (EquidadMax - EquidadMin) * Math.Pow(t, p[PPreflopCurvatura]);
        double f = 0.5 + p[PPreflopSesgo] + p[PPreflopEscala] * (curva - 0.5);
        if (fila == columna) return f + p[PBonusPareja];
        if (fila < columna) f += p[PBonusSuited];
        int distancia = Math.Abs(fila - columna); // 1 = conectores, 3 = dos huecos
        return distancia <= 3 ? f + p[PBonusConectividad] * (4 - distancia) / 3.0 : f;
    }

    private static int IndiceMatriz169(Card c0, Card c1)
    {
        int r0 = ClampInt(c0.Rank - 2, 0, 12), r1 = ClampInt(c1.Rank - 2, 0, 12);
        int hi = Math.Max(r0, r1), lo = Math.Min(r0, r1);
        return c0.Suit == c1.Suit ? lo * 13 + hi : hi * 13 + lo;
    }

    /// <summary>Llena ComboA/ComboB con los 1326 combos en orden barajado fijo (los vecinos no comparten carta) y da su percentil.</summary>
    private static double[] ConstruirCombos()
    {
        int n = 0;
        for (int a = 0; a < Card.DeckSize; a++)
            for (int b = a + 1; b < Card.DeckSize; b++) { ComboA[n] = a; ComboB[n] = b; n++; }
        var rng = new Random(169);
        for (int i = NumCombos - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (ComboA[i], ComboA[j]) = (ComboA[j], ComboA[i]);
            (ComboB[i], ComboB[j]) = (ComboB[j], ComboB[i]);
        }
        var percentil = new double[NumCombos];
        for (int i = 0; i < NumCombos; i++) percentil[i] = PercentilPreflop169[IndiceMatriz169(new Card(ComboA[i]), new Card(ComboB[i]))];
        return percentil;
    }

    private static double[] CalcularPercentilesPreflop()
    {
        double[] percentil = new double[169];
        for (int i = 0; i < 169; i++)
        {
            double valor = TablaRangoRivales[i];
            double combosMejores = 0;
            for (int j = 0; j < 169; j++)
            {
                if (TablaRangoRivales[j] >= valor)
                {
                    int f = j / 13, c = j % 13;
                    combosMejores += f == c ? 6 : (f < c ? 4 : 12);
                }
            }
            percentil[i] = combosMejores / 1326.0;
        }
        return percentil;
    }

    private PerfilRival ObtenerOCrearPerfil(string nombre)
    {
        if (!_perfiles.TryGetValue(nombre, out PerfilRival p)) _perfiles[nombre] = p = new PerfilRival();
        return p;
    }

    private static double Clamp01(double v) => v < 0.0 ? 0.0 : (v > 1.0 ? 1.0 : v);
    private static double Clamp(double v, double min, double max) => v < min ? min : (v > max ? max : v);
    private static int ContarBits(int x)
    {
        int n = 0;
        for (; x != 0; x &= x - 1) n++;
        return n;
    }

    private static int ClampInt(int v, int min, int max) => v < min ? min : (v > max ? max : v);
}