using System;
using System.Collections.Generic;
using System.Diagnostics;
using AgentsPoker.Core;

/// <summary>
/// FI — Agente autonomo hibrido para Limit Texas Hold'em 6-Max (AgentsPoker SDK v0.3.0)
/// </summary>
public sealed class FI : IPokerAgent, IHandObserver
{
    // Presupuesto estricto bajo reloj: corte suave en 180 ms y corte duro en 220 ms (meta < 300 ms en bench, limite 1000 ms en Arena Unity/Mono).
    private const int PresupuestoSimulacionMs = 175;

    private readonly Random _rng = new Random(20261016);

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
        -0.8286, -3.1987, -0.3363, 0.4752, -0.3453, 1.1919, 0.3798, -0.4648, -1.8383, -0.3310, 2.4398, -1.4472, 
        4.2016, -0.7177, 1.1935, -0.8423, -2.5926, -0.0575, 1.8307, 0.8871, 0.9420, -0.8575, -1.9259, -1.7711, 
        -0.3174, 1.7263, -3.8341, -1.6826, -0.0777, 5.3249, 1.9356, -2.0987, 1.9862, -0.1090, 0.0830, 1.9358, 
        1.1542, 2.4319, 0.9588, -1.3631, -0.8247, 3.6953, 0.6256, 2.5116, 1.9521, 0.4225, 0.2619, 1.6891, 
        2.2736, -0.4348, 1.9162, -0.2367, -0.1077, -0.2982, -0.0739, 2.4632, 1.7722, 0.7175, -2.1897, -1.0308, 
        -2.7845, -2.0177, -1.3343, 3.4023, -2.7222, 0.5479, 2.3299, 4.1076, 2.2561, 2.8759, 2.0064, -0.5365, 
        1.5259, 0.4907, 0.3193, -1.7893, 2.0723, -1.5077, -0.3924, 1.3340, -3.4738, 3.6196, -2.5560, -2.8418, 
        -0.1166, -0.6544, -2.7570, 0.5448, 1.5725, -0.5600, 2.8017, 0.4234, -0.2295, -0.5335, 0.9577, 0.4386, 
        0.4432, -1.2685, 0.5819, 1.0968, 1.8330, -1.6735, 2.0239, 0.5605, 1.0359, 0.7772, 1.5185, -1.8141, 
        2.3611, 0.8110, -3.8671, 3.2933, -2.7399, 1.2877, 2.1920, 0.7871, -4.8173, 2.1447, 1.5731, -0.0932, 
        3.2053, 1.7892, 0.1780, -0.2136, 0.9373, -0.0602, 3.4713, -0.2537, 1.5534, 1.9788, 0.2589, 1.1541, 
        2.0209, 2.7738, -2.2437, -1.6481, -0.2418, -1.1425, -1.4091, 1.4241, 0.2335, 2.6464, 3.4239, 0.6878, 
        -2.2083, -1.3398, 3.0155, 1.7963, 1.4854, 5.8752, 2.7501, 0.0125, 0.3114, 0.3356, 1.9182, 1.8312, 
        -1.0523, -0.5190, -1.3729, 3.1918, -0.5335, -1.0282, 2.6776, 2.8273, -0.0940, 0.7617, 0.9437, 2.2306, 
        0.5962, 1.1967, 0.3997, 0.0068, -1.4412, -1.4575, -2.0467, 1.0202, -1.9214, -0.4160, 0.5306, 1.0113, 
        0.6700, -1.8051, -3.6205, 0.9708, 0.8423, -0.1415, -0.5289, 2.5072, -1.4705, 0.4318, -1.1274, 3.5030, 
        -0.6645, -2.5008, -4.6509, 2.2528, -1.1969, -3.0214, -3.3717, 2.1077, -1.5680, -2.7538, 0.8651, 0.7077, 
        -0.6906, 2.8987, 0.6669, 0.7332, 0.1552, -2.4496, -1.1683, 0.4498, -0.1112, -2.2094, 0.2111, 2.0764, 
        -0.2496, 0.2612, -1.6299, 1.2968, -3.5362, 2.1293, -1.0283, 0.2211, 1.3590, 2.0168, 0.8151, -1.2583, 
        0.0846, 1.9926, -3.0844, -1.3105, 0.7019, 2.1877, 0.6607, -0.2395, 1.6180, -0.4666, 2.1287, -0.0506, 
        -3.3229, 0.0951, -1.1690, -0.6895, 1.2180, 0.7355, -1.6344, 3.2149, -0.3460, 0.8481, 1.5970, -3.5062, 
        -1.1034, 1.7149, 0.3851, 0.1874, 0.2120, -3.3132, -0.8112, -0.1552, 1.5827, 1.1195, 1.1395, -2.2188, 
        0.0534, 1.9981, 0.6169, -0.3745, -1.6969, -0.8963, -0.7656, 1.0414, -1.0065, -1.8277, -3.4300, -0.0158, 
        -2.7219, -1.7148, -2.1220, 1.5150, 3.2051, -0.9153, -1.9412, -0.9469, -1.6632, -3.0688, 0.2694, 2.3752, 
        -1.9383, -0.7792, -0.2214, 0.1321, -1.6702, 2.7374, 2.8285, 2.6955, 1.7038, -1.7996, -1.7631, 0.1877, 
        -1.7160, -0.3106, 5.5448, 0.0947, -0.2755, -1.7870, -2.1033, 0.8940, 1.8207, 2.3880, 0.4381, -0.9372, 
        2.1941, -3.5509, -0.9091, -0.7671, 0.6187, 1.5068, 2.8417, -1.8281, 0.7503, -0.3878, 0.6862, 1.8516, 
        -0.8582, -1.9463, 1.2051, 0.0138, -0.9511, 0.7853, -1.5969, 0.1663, 2.3389, -1.8061, -0.3487, 4.2796, 
        -1.4151, -1.2907, 1.6474, -1.0758, 3.3072, 0.6432, 0.2497, -0.8733, -0.1880, -0.6251, -2.5390, -0.9783, 
        2.7441, 5.1827, -1.8730, -1.2731, 1.4247, -1.8393, 3.6543, -3.0443, -0.1774, 2.6533, -1.0304, -0.7737, 
        -0.4527, 1.3141, -3.0879, 3.6569, -2.7533, 0.6486, 1.0450, 0.1605, -3.5276, -0.8187, -1.2354, -1.1034, 
        2.6869, 1.1259, -1.8610, -0.9195, -0.4354, -1.8359, 0.5239, -1.2727, -2.7652, -1.3536, -2.6306, -1.0839, 
        0.2914, -2.0005, -0.0705, 3.9847, 1.0313, 3.8734, -1.6522, 2.7644, -1.9057, 2.0563, -1.1313, 1.6444, 
        1.7188, -4.4061, -0.9717, -1.6839, 3.1912, 1.2397, 0.4538, -1.9464, -1.2742, -0.9876, 0.7579, -0.9971, 
        -1.9354, 3.4060, -1.2232, -3.1354, 0.9474, 1.8478, 1.7957, 2.4450, -0.2015, -1.8499, 0.0621, 0.6042, 
        -2.2103, 0.0264, -0.2752, 3.2808, 0.0578, 1.0288, 4.4567
    };
    // </AUTO-PESOS>

    // Percentil de cada clase de la matriz base (rango fijo del modelo de rivales; no depende del candidato).
    // Declarado despues de ParametrosBase (los inicializadores static se ejecutan en orden textual).
    private static readonly double[] PercentilPreflop169 = CalcularPercentilesPreflop();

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

    /// <summary>
    /// Value Object: lectura de un rival activo en la mano actual para el muestreo de Monte Carlo.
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

    public void Initialize(string agentName) => _perfiles.Clear();

    public ActionType GetAction(PlayerObservation o)
    {
        var reloj = Stopwatch.StartNew();
        try
        {
            if (o == null || o.HoleCards == null || o.HoleCards.Count < 2) return ActionType.CALL;

            // 1. Analisis de contexto de torneo (ICM y burbuja)
            int conFichas = 0, mejorStackQueYo = 0;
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
                    if (ps.Seat != o.Seat && stackTotal > totalMiStackEfectivo) mejorStackQueYo++;
                }
            }
            int cuposClasificacion = Math.Max(1, Math.Min(3, Math.Max(2, conFichas) - 1));
            for (int i = 0; i < conFichas - 1; i++)
                for (int j = i + 1; j < conFichas; j++)
                    if (stacksMesa[j] > stacksMesa[i])
                        (stacksMesa[i], stacksMesa[j]) = (stacksMesa[j], stacksMesa[i]);

            int idxBurbuja = Math.Min(conFichas - 1, cuposClasificacion);
            int stackCorte = conFichas > cuposClasificacion ? stacksMesa[idxBurbuja] : 0;
            double margenSobreBurbujaBb = (totalMiStackEfectivo - stackCorte) / (double)Math.Max(1, o.BigBlind);
            double progresoMesa = Clamp01(o.HandNumber / 30.0);
            bool rectaFinal = o.HandNumber >= 16;
            bool enZonaSeguraFinal = rectaFinal && (mejorStackQueYo + 1) <= cuposClasificacion && margenSobreBurbujaBb >= 12.0;
            bool necesitaRemontar = rectaFinal && (mejorStackQueYo + 1) > cuposClasificacion && margenSobreBurbujaBb < 0.0;
            double presionBurbuja = enZonaSeguraFinal ? 1.0 : (necesitaRemontar ? -1.0 : Clamp(margenSobreBurbujaBb / 40.0, -0.8, 0.8));

            int n = Math.Max(2, nSeats);
            double posicionNorm = o.Seat == o.ButtonSeat ? 1.0 : Clamp01(((o.Seat - o.ButtonSeat + n) % n) / (double)Math.Max(1, n - 1));

            bool estoyEnPosicion = o.Seat == o.ButtonSeat;
            if (!estoyEnPosicion && o.Players != null)
            {
                int miOrden = o.Seat == o.ButtonSeat ? nSeats : (o.Seat - o.ButtonSeat + nSeats) % nSeats;
                estoyEnPosicion = true;
                for (int i = 0; i < nSeats; i++)
                {
                    PublicPlayerState ps = o.Players[i];
                    if (ps == null || ps.Seat == o.Seat || !ps.IsActive) continue;
                    int ordenRival = ps.Seat == o.ButtonSeat ? nSeats : (ps.Seat - o.ButtonSeat + nSeats) % nSeats;
                    if (ordenRival > miOrden) { estoyEnPosicion = false; break; }
                }
            }

            // 2. Perfil del agresor y tendencias de mesa
            double vpipAgresor = 0.28, agresionAgresor = 0.32, foldRateMesa = 0.38;
            string ultimoAgresor = null;
            if (o.ActionHistory != null)
            {
                for (int i = o.ActionHistory.Count - 1; i >= 0; i--)
                {
                    ActionRecord a = o.ActionHistory[i];
                    if (a.Seat != o.Seat && (a.Kind == ActionKind.Bet || a.Kind == ActionKind.Raise))
                    {
                        ultimoAgresor = a.PlayerName;
                        break;
                    }
                }
            }
            if (!string.IsNullOrEmpty(ultimoAgresor) && _perfiles.TryGetValue(ultimoAgresor, out PerfilRival pAgresor))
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
                        if (ultimoAgresor == null) { vpipAgresor = p.Vpip; agresionAgresor = p.Agresion; }
                    }
                    else sumaFold += 0.38;
                    contados++;
                }
                if (contados > 0) foldRateMesa = sumaFold / contados;
            }

            int rivalesActivos = Math.Max(1, o.ActivePlayerCount - 1);
            double fuerzaPreflop = _p[IndiceMatriz169(o.HoleCards[0], o.HoleCards[1])];

            // 3. Rama Preflop
            if (o.Street == Street.Preflop || o.Board == null || o.Board.Count == 0)
            {
                double equidadMc = EstimarEquidadConBeliefState(o, rivalesActivos, reloj, 45);
                double fuerzaCombinada = 0.62 * fuerzaPreflop + 0.38 * equidadMc;
                double umbralApertura = _p[OffsetEscalares + 0] - _p[OffsetEscalares + 1] * posicionNorm;
                if (foldRateMesa > 0.45 && posicionNorm >= 0.60) umbralApertura -= 0.05;
                if (enZonaSeguraFinal) umbralApertura += 0.07;
                else if (necesitaRemontar) umbralApertura -= 0.04;

                if (o.BetsThisStreet <= 1)
                {
                    if (o.CanRaise && fuerzaPreflop >= umbralApertura) return ActionType.RAISE;
                    if (o.ToCall == 0) return ActionType.CALL;
                    if (o.Seat == o.SmallBlindSeat && o.ToCall <= o.SmallBlind && fuerzaCombinada >= o.PotOdds + 0.04 && !enZonaSeguraFinal)
                        return ActionType.CALL;
                    if (o.ToCall <= o.SmallBlind && equidadMc >= o.PotOdds + 0.06) return ActionType.CALL;
                    return ActionType.FOLD;
                }

                double ajusteAgresor = (vpipAgresor - 0.28) * 0.22 + (agresionAgresor - 0.35) * 0.12;
                double umbral3Bet = _p[OffsetEscalares + 2] + _p[OffsetEscalares + 3] * Math.Max(0, o.BetsThisStreet - 2) - ajusteAgresor;
                double umbralCallSubida = _p[OffsetEscalares + 4] + _p[OffsetEscalares + 5] * Math.Max(0, o.BetsThisStreet - 2) - ajusteAgresor;
                if (enZonaSeguraFinal) { umbral3Bet += 0.08; umbralCallSubida += 0.07; }

                if (o.CanRaise && fuerzaPreflop >= umbral3Bet && equidadMc >= _p[OffsetEscalares + 6]) return ActionType.RAISE;
                if (o.ToCall == 0) return ActionType.CALL;

                double bonoPosicionOCiega = (estoyEnPosicion || o.Seat == o.BigBlindSeat) ? 0.03 : -0.02;
                if (fuerzaPreflop + bonoPosicionOCiega >= umbralCallSubida && equidadMc + 0.03 >= o.PotOdds) return ActionType.CALL;
                return ActionType.FOLD;
            }

            // 4. Rama Postflop: proyectos latentes y equidad realizada
            double potencialDraws = 0.0;
            if (o.Board.Count >= 3 && o.Board.Count < 5)
            {
                int[] conteoPalos = new int[4];
                bool[] mascaraRangos = new bool[15];
                conteoPalos[(int)o.HoleCards[0].Suit]++; mascaraRangos[o.HoleCards[0].Rank] = true;
                conteoPalos[(int)o.HoleCards[1].Suit]++; mascaraRangos[o.HoleCards[1].Rank] = true;
                for (int i = 0; i < o.Board.Count; i++)
                {
                    conteoPalos[(int)o.Board[i].Suit]++;
                    mascaraRangos[o.Board[i].Rank] = true;
                }
                int maxPalo = Math.Max(Math.Max(conteoPalos[0], conteoPalos[1]), Math.Max(conteoPalos[2], conteoPalos[3]));
                if (conteoPalos[(int)o.HoleCards[0].Suit] == maxPalo || conteoPalos[(int)o.HoleCards[1].Suit] == maxPalo)
                {
                    if (maxPalo == 4) potencialDraws += o.Board.Count == 3 ? 0.045 : 0.025;
                    else if (maxPalo == 3 && o.Board.Count == 3) potencialDraws += 0.028;
                }
                int maxVentana5 = 0;
                for (int ini = 1; ini <= 10; ini++)
                {
                    int cnt = 0;
                    for (int off = 0; off < 5; off++)
                        if (mascaraRangos[ini + off == 1 ? 14 : ini + off]) cnt++;
                    if (cnt > maxVentana5) maxVentana5 = cnt;
                }
                if (maxVentana5 == 4) potencialDraws += o.Board.Count == 3 ? 0.032 : 0.018;
                else if (maxVentana5 == 3 && o.Board.Count == 3 && Math.Abs(o.HoleCards[0].Rank - o.HoleCards[1].Rank) <= 4)
                    potencialDraws += 0.016;
                potencialDraws = Math.Min(0.09, potencialDraws);
            }

            double factorEqr = estoyEnPosicion ? 1.04 : Math.Max(0.89, 0.96 - 0.025 * Math.Max(0, rivalesActivos - 1));
            double equidadEfectiva = Clamp01(EstimarEquidadConBeliefState(o, rivalesActivos, reloj) * factorEqr + potencialDraws);

            double costoQuietudNorm = 0.0, potOddsEfectivas = 0.0;
            if (o.ToCall > 0)
            {
                int apuestasRestantesCap = Math.Max(0, o.MaxBetsPerStreet - o.BetsThisStreet);
                double probGuerra = Clamp01((agresionAgresor - 0.22) * 0.65 * Math.Min(2, rivalesActivos));
                double sobrecosto = apuestasRestantesCap > 0 ? o.BetSize * 0.35 * probGuerra * Math.Min(2, apuestasRestantesCap) : 0.0;
                double costoEfectivo = o.ToCall + sobrecosto;
                double boteEfectivo = o.Pot + costoEfectivo;
                costoQuietudNorm = Clamp01(costoEfectivo / Math.Max(1.0, o.BetSize * 2.5));
                potOddsEfectivas = boteEfectivo <= 0.0 ? 0.0 : Clamp01(costoEfectivo / boteEfectivo);
            }

            // 5. Inferencia Red Neuronal MLP
            _mlpX[0] = equidadEfectiva;
            _mlpX[1] = potOddsEfectivas;
            _mlpX[2] = equidadEfectiva - potOddsEfectivas;
            _mlpX[3] = ((int)o.Street) / 3.0;
            _mlpX[4] = o.MaxBetsPerStreet > 0 ? o.BetsThisStreet / (double)o.MaxBetsPerStreet : 0.0;
            _mlpX[5] = rivalesActivos / 5.0;
            _mlpX[6] = posicionNorm;
            _mlpX[7] = Clamp01(o.Pot / Math.Max(1.0, o.MyStack + o.Pot));
            _mlpX[8] = vpipAgresor;
            _mlpX[9] = agresionAgresor;
            _mlpX[10] = foldRateMesa;
            _mlpX[11] = potencialDraws * 10.0;
            _mlpX[12] = costoQuietudNorm;
            _mlpX[13] = presionBurbuja;
            _mlpX[14] = progresoMesa;
            _mlpX[15] = fuerzaPreflop;

            for (int j = 0; j < 12; j++)
            {
                double suma = _p[OffsetB1 + j];
                int off = OffsetW1 + j * 16;
                for (int i = 0; i < 16; i++) suma += _p[off + i] * _mlpX[i];
                _mlpH[j] = Math.Tanh(suma);
            }
            for (int k = 0; k < 3; k++)
            {
                double suma = _p[OffsetB2 + k];
                for (int j = 0; j < 12; j++) suma += _p[OffsetW2 + j * 3 + k] * _mlpH[j];
                _mlpY[k] = Math.Tanh(suma);
            }
            double deltaFold = _mlpY[0], deltaCall = _mlpY[1], deltaRaise = _mlpY[2];

            // 6. Seleccion de accion postflop y fold equity
            double equidadMediaNeutral = 1.0 / (rivalesActivos + 1.0);
            double umbralRaise = Math.Max(_p[OffsetEscalares + 7], equidadMediaNeutral + _p[OffsetEscalares + 8]);
            if (vpipAgresor > 0.45 && agresionAgresor < 0.28) umbralRaise -= 0.03;
            bool contraManiaco = agresionAgresor > 0.54;
            if (contraManiaco && o.BetsThisStreet >= 2) umbralRaise += 0.05;

            double impulsoMlpRaise = (deltaRaise - deltaCall) * _p[OffsetEscalares + 9];
            double impulsoMlpCall = (deltaCall - deltaFold) * _p[OffsetEscalares + 10];
            if (enZonaSeguraFinal) { umbralRaise += 0.08; impulsoMlpCall -= 0.03; }
            else if (necesitaRemontar) umbralRaise -= 0.04;

            if (!o.IsFacingBet && o.CanRaise)
            {
                if (equidadEfectiva + impulsoMlpRaise >= umbralRaise) return ActionType.RAISE;

                if (!enZonaSeguraFinal && rivalesActivos <= 2 && _numLecturas > 0)
                {
                    double pFoldTodos = 1.0;
                    bool convieneFold = true;
                    for (int i = 0; i < _numLecturas; i++)
                    {
                        if (_lecturasActivos[i].EsStation || _lecturasActivos[i].MuestrasFold < 3) { convieneFold = false; break; }
                        pFoldTodos *= _lecturasActivos[i].FoldAnteApuesta * 0.90;
                    }
                    if (convieneFold)
                    {
                        double euApostar = pFoldTodos * o.Pot + (1.0 - pFoldTodos) * (equidadEfectiva * (o.Pot + 2.0 * o.BetSize) - o.BetSize);
                        if (euApostar > equidadEfectiva * o.Pot + 0.25 * o.BigBlind) return ActionType.RAISE;
                    }
                }
                return ActionType.CALL;
            }

            if (o.CanRaise && equidadEfectiva + impulsoMlpRaise >= umbralRaise + 0.05 * o.BetsThisStreet) return ActionType.RAISE;
            if (o.ToCall == 0) return ActionType.CALL;

            double bonoBluffCatch = contraManiaco ? _p[OffsetEscalares + 11] : (agresionAgresor > 0.42 ? _p[OffsetEscalares + 12] : 0.0);
            double bonoImpliedOdds = 0.0;
            if (o.Street == Street.Flop && potencialDraws >= 0.07) bonoImpliedOdds = _p[OffsetEscalares + 13];
            else if (o.Street == Street.Turn && potencialDraws >= 0.05) bonoImpliedOdds = _p[OffsetEscalares + 14];

            if (equidadEfectiva + bonoBluffCatch + bonoImpliedOdds + impulsoMlpCall >= potOddsEfectivas) return ActionType.CALL;
            return ActionType.FOLD;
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

    private double EstimarEquidadConBeliefState(PlayerObservation o, int rivales, Stopwatch reloj, int limiteMsOpcional = PresupuestoSimulacionMs)
    {
        int limiteMs = Math.Min(limiteMsOpcional, PresupuestoSimulacionMs);
        for (int i = 0; i < Card.DeckSize; i++) _cartasUsadas[i] = false;

        Card miC0 = o.HoleCards[0], miC1 = o.HoleCards[1];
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
            if (!_cartasUsadas[i]) _mazoDisponible[disponibles++] = i;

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
                    l.Vpip = perf.Vpip; l.Pfr = perf.Pfr; l.Agresion = perf.Agresion;
                    l.Honestidad = perf.Honestidad; l.TasaFarol = perf.TasaFarol;
                    l.FoldAnteApuesta = perf.FoldAnteApuesta; l.EsStation = perf.EsCallingStation;
                    l.MuestrasFold = perf.EnfrentoApuestaPostflop;
                }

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
                        else if (agresiva) l.AgresionesPostflop++;
                        else if (a.Kind == ActionKind.Call) l.PagosPostflop++;
                    }
                }
                _lecturasActivos[idx++] = l;
            }
        }
        _numLecturas = Math.Min(idx, rivales);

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
            : 14000;

        while (simulaciones < maxSims)
        {
            if (_simulacionesFijas == 0)
            {
                if ((simulaciones & 31) == 0 && simulaciones >= 280 && reloj.ElapsedMilliseconds >= limiteMs) break;
                if ((simulaciones & 63) == 0 && reloj.ElapsedMilliseconds >= 220) break;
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
                Card rc0 = default, rc1 = default;

                for (int intento = 0; intento < 6; intento++)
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

                    if (r >= _numLecturas || intento == 5) break;

                    ref LecturaRival l = ref _lecturasActivos[r];
                    double peso = 1.0;
                    double percentil = PercentilPreflop169[IndiceMatriz169(rc0, rc1)];
                    if (l.SubioPreflop)
                    {
                        if (percentil > Clamp(l.Pfr * 1.15, 0.06, 0.60)) peso *= 0.12;
                    }
                    else if (l.PusoFichasPreflop)
                    {
                        if (percentil > Clamp(l.Vpip * 1.10, 0.15, 0.95)) peso *= 0.25;
                    }

                    if (cartasBoard >= 3 && (l.AgresionesPostflop > 0 || l.PagosPostflop > 0))
                    {
                        double conexion = 0.2;
                        int valor = HandEvaluator.Evaluate(rc0, rc1, o.Board);
                        HandCategory cat = HandEvaluator.GetCategory(valor);
                        bool p0 = false, p1 = false;
                        int maxBoard = 0, parejasBoard = 0;
                        for (int bi = 0; bi < cartasBoard; bi++)
                        {
                            int br = o.Board[bi].Rank;
                            if (br > maxBoard) maxBoard = br;
                            if (br == rc0.Rank) p0 = true;
                            if (br == rc1.Rank) p1 = true;
                            for (int bj = bi + 1; bj < cartasBoard; bj++)
                                if (o.Board[bj].Rank == br) parejasBoard++;
                        }
                        if (cat >= HandCategory.TwoPair && (parejasBoard == 0 || rc0.Rank == rc1.Rank || p0 || p1 || cat >= HandCategory.Straight))
                            conexion = 1.0;

                        if (conexion < 1.0)
                        {
                            if (rc0.Rank == rc1.Rank && rc0.Rank > maxBoard) conexion = 0.9;
                            else if (p0 || p1) conexion = Math.Max(p0 ? rc0.Rank : 0, p1 ? rc1.Rank : 0) == maxBoard ? 0.85 : 0.7;
                            else if (rc0.Rank == rc1.Rank) conexion = 0.7;
                            else if (cartasBoard < 5)
                            {
                                int s0 = 0, s1 = 0, mascara = (1 << rc0.Rank) | (1 << rc1.Rank);
                                for (int bi = 0; bi < cartasBoard; bi++)
                                {
                                    if (o.Board[bi].Suit == rc0.Suit) s0++;
                                    if (o.Board[bi].Suit == rc1.Suit) s1++;
                                    mascara |= 1 << o.Board[bi].Rank;
                                }
                                bool proyectoColor = (rc0.Suit == rc1.Suit && s0 >= 2) || s0 >= 3 || s1 >= 3;
                                bool proyectoEscalera = false;
                                if ((mascara & (1 << 14)) != 0) mascara |= 1 << 1;
                                for (int ini = 1; ini <= 10 && !proyectoEscalera; ini++)
                                {
                                    int cnt = 0; bool usaPropia = false;
                                    for (int off = 0; off < 5; off++)
                                    {
                                        int rk = ini + off;
                                        if ((mascara & (1 << rk)) == 0) continue;
                                        cnt++;
                                        int rr = rk == 1 ? 14 : rk;
                                        if (rr == rc0.Rank || rr == rc1.Rank) usaPropia = true;
                                    }
                                    if (cnt >= 4 && usaPropia) proyectoEscalera = true;
                                }
                                if (proyectoColor || proyectoEscalera) conexion = 0.5;
                            }
                        }

                        if (l.AgresionesPostflop > 0 && l.Agresion < 0.60)
                        {
                            double f = conexion >= 1.0 ? 1.0
                                     : conexion >= 0.7 ? Clamp(1.15 - 0.6 * l.Honestidad, 0.45, 1.0)
                                     : conexion >= 0.45 ? 0.55
                                     : Clamp(0.10 + 0.9 * l.TasaFarol, 0.08, 0.6);
                            peso *= l.AgresionesPostflop >= 2 ? f * f : f;
                        }
                        else if (l.PagosPostflop > 0 && !l.EsStation)
                        {
                            peso *= conexion >= 0.45 ? 1.0 : 0.45;
                        }
                    }

                    if (_rng.NextDouble() < peso) break;
                }
                cursorMazo += 2;

                int valorRival = HandEvaluator.Evaluate(rc0, rc1, _boardSimulado);
                if (valorRival > valorMio) { superado = true; break; }
                if (valorRival == valorMio) empates++;
            }

            if (!superado) puntosAcumulados += 1.0 / (1 + empates);
            simulaciones++;
        }

        return simulaciones == 0 ? 0.5 : puntosAcumulados / simulaciones;
    }

    public static double EvaluarFuerzaPreflopIsomorfica(Card c0, Card c1) => ParametrosBase[IndiceMatriz169(c0, c1)];

    private static int IndiceMatriz169(Card c0, Card c1)
    {
        int r0 = ClampInt(c0.Rank - 2, 0, 12), r1 = ClampInt(c1.Rank - 2, 0, 12);
        int hi = Math.Max(r0, r1), lo = Math.Min(r0, r1);
        return c0.Suit == c1.Suit ? lo * 13 + hi : hi * 13 + lo;
    }

    private static double[] CalcularPercentilesPreflop()
    {
        double[] percentil = new double[169];
        for (int i = 0; i < 169; i++)
        {
            double valor = ParametrosBase[i];
            double combosMejores = 0;
            for (int j = 0; j < 169; j++)
            {
                if (ParametrosBase[j] >= valor)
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
    private static int ClampInt(int v, int min, int max) => v < min ? min : (v > max ? max : v);
}
