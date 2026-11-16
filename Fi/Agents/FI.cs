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
        1.2389, -3.5226, 0.6848, 0.6523, 0.5031, 0.3857, 0.6484, -0.4959, -3.6283, 0.4573, 3.5561, 2.1197, 
        5.4542, -1.9829, 1.4271, 2.3735, -2.5156, 1.1247, 3.3907, 2.6061, -1.3212, -3.2020, 0.8676, -4.8058, 
        3.7814, 1.8869, -1.0944, -4.8527, -0.6868, 5.7311, 1.5716, -1.8469, 1.5641, 0.3675, 3.0270, 1.0682, 
        1.6385, 2.3923, 2.7947, -3.4527, 1.5203, 7.5712, 0.0169, 3.4201, 3.9636, -0.9239, 0.7152, 1.9811, 
        3.0617, 2.0846, 1.1286, 0.3079, 0.9535, 2.2743, -2.3568, 4.6530, 0.8824, -0.7858, -2.0308, -2.2260, 
        -2.8944, -2.7882, 0.3932, 1.0737, -3.5044, 1.7373, 3.3426, 2.5577, 2.2531, 4.0726, -0.1206, -0.4873, 
        2.7122, -0.0344, 3.5492, -4.4325, 2.1566, -3.4908, -0.2878, 1.9163, -0.9087, 3.2382, -2.9995, -1.5796, 
        0.2855, -1.2056, -0.2767, -0.7523, 0.4743, 0.5082, 3.0528, -1.1496, -0.0249, -0.4908, -1.8493, 1.5172, 
        -0.6460, 0.5561, -1.4642, -1.0825, 0.7706, 0.4004, 2.6664, 1.5682, -1.4338, -2.5409, 0.7637, -0.8977, 
        2.1751, -1.0263, -2.9910, 7.9094, -2.6079, 2.0004, 5.2695, -2.1308, -3.6600, 3.1035, 1.7856, 0.2773, 
        3.5985, 4.6999, -0.0762, 2.1315, 1.3854, -2.7629, 0.1448, 0.9244, 4.4302, 2.9200, 0.0440, 2.3472, 
        0.6899, 3.9740, -0.4806, -3.8457, -1.6028, 2.7137, -3.1300, -0.3259, -0.7463, 2.0961, 6.6251, 1.8442, 
        1.4392, -0.8319, 2.2995, 0.7350, 0.7832, 6.7537, 3.7682, 0.8518, 0.3110, 0.4711, 1.6468, 2.5657, 
        -0.2879, -1.1910, -1.2609, 2.4930, 1.0670, -2.7190, 0.6339, 1.9662, 0.2870, -0.0277, 0.4804, 2.8251, 
        0.6401, 2.0383, -0.3809, -0.1300, -5.1724, -4.9113, -2.0551, -0.4762, -3.4181, -1.1356, 2.7429, 0.1185, 
        -0.4567, -1.3296, 0.4700, 1.7422, -0.3420, 1.2807, 1.3425, 1.1161, -0.1942, -0.6068, -0.7103, 3.1598, 
        -3.8787, -2.5200, -3.3261, 3.6669, -4.4722, -0.7476, -3.2748, 0.8381, 0.1782, -2.2763, 1.9400, -1.0163, 
        -1.4001, 5.2924, 1.2946, 1.7745, -2.8703, -4.5072, -0.8590, 2.4958, 1.8939, -3.7712, -0.7489, 1.4918, 
        -0.5984, -0.9762, 0.1498, 0.9971, -6.8417, 3.5814, -1.1442, 0.0063, 3.4244, 1.4714, 1.3535, -2.2686, 
        0.9812, 4.0070, -4.8450, -4.1444, -1.4278, 3.2509, 0.9465, -0.4085, 0.6894, -0.0958, 3.1997, 1.6054, 
        -2.6735, 0.6542, -0.2642, -1.8136, -0.4098, 0.4945, -0.7717, 1.9202, 0.6968, -0.7583, 2.1020, -3.8962, 
        -1.7344, 1.4017, -0.3161, 0.6699, -1.4946, -0.5512, -1.4857, -0.1792, 1.9423, 0.1138, -0.1754, -3.1605, 
        1.1406, 4.4874, -2.3372, 0.0859, -2.0876, 0.3341, -1.1712, 2.2667, 0.1479, -3.4047, -6.4097, 0.1908, 
        -2.8819, -0.1114, -1.3213, 2.3354, 1.0934, 0.6740, -0.2108, 2.7661, -2.9032, -4.5051, -1.6253, 3.1526, 
        -0.9601, 2.3778, 2.3294, 1.5812, -3.1211, 2.9101, 4.5190, 2.5363, 2.8151, -1.2000, -0.6675, 3.4268, 
        -3.4345, -1.9607, 6.6787, -1.4515, -1.1748, -0.9096, -0.7022, 1.9621, 3.1417, 3.3782, 2.9837, 2.0643, 
        1.7815, -4.3931, -2.7609, 2.1354, 3.8357, 4.1938, 2.3110, -4.0191, 0.0196, -0.5020, 1.7270, 0.7250, 
        2.8736, -0.4013, -0.1004, 0.3725, -0.6356, -1.4538, -1.1365, -0.9768, 2.8660, -1.4811, 0.5008, 2.8641, 
        -4.3248, -1.8826, 0.2347, -2.1642, 1.8048, 3.3156, 0.7244, -0.4932, -1.6908, -0.2668, -1.6415, -1.2872, 
        1.8919, 5.0384, -0.9339, -2.7598, 3.3266, -1.9878, 4.8309, -4.3984, -1.1282, 4.4880, 1.9743, -0.7653, 
        0.4180, 3.8745, -2.3470, -0.5194, -4.2810, 1.1797, 1.6021, -1.2581, -0.8322, -2.2774, -4.5071, -3.3992, 
        2.1069, -0.5801, -4.6105, 0.6700, 1.7090, -1.6086, 1.7003, -4.1861, -3.8938, -1.8875, -5.5574, -2.7721, 
        -0.5825, -0.7939, -0.2466, 3.7925, -1.5586, 4.2235, -1.5738, 1.8741, -1.9154, 3.9491, -0.1287, 2.2607, 
        0.9949, -3.8645, -1.2639, -1.3652, 5.0165, 5.1763, -1.5483, -1.0388, -1.3676, -3.5419, -0.6684, -1.3671, 
        -5.3546, 6.6382, -0.2687, -3.9739, -1.3609, 4.0649, 4.4325, 0.0169, -0.9915, 0.7920, 0.5058, 2.3974, 
        -2.5573, 2.0675, -1.0159, 4.6875, -0.0795, 0.5594, 2.5620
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
