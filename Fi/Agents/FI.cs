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
        1.0902, -3.3382, 0.4238, 0.0647, 0.1506, -0.3077, 1.7652, 0.2350, -3.4994, 0.9980, 2.3998, 1.3184, 
        3.7729, -0.1923, 1.1780, 0.9797, -2.1939, 0.2506, 2.7803, 1.4077, -0.4561, -2.0613, 1.6166, -4.5581, 
        3.6202, 1.9925, -1.0456, -4.0547, -0.5998, 5.2624, 2.4386, -1.8890, 2.6349, 0.3764, 2.7762, 0.9767, 
        1.7310, 3.0384, 2.0120, -2.2113, 1.0875, 7.0438, 1.4020, 3.3512, 3.3755, -1.0628, 0.7251, 0.6071, 
        2.5932, 0.7465, 2.0469, 0.8400, 1.4283, 1.7770, -0.7184, 4.5070, 1.7659, 0.6018, -2.1962, -3.1217, 
        -2.5830, -1.5006, -0.7743, -0.0725, -3.9930, 2.1305, 3.2294, 3.3269, 2.4088, 3.6524, 0.4072, 0.1364, 
        2.4637, 0.7450, 3.6977, -3.9633, 2.5608, -2.9574, -0.5198, 2.7265, -1.7449, 3.0652, -2.9368, -2.6028, 
        -0.1027, -0.8139, -2.1044, -0.4836, 0.5367, 0.1623, 3.7352, -0.5092, 0.3262, 0.2219, -1.9582, 1.4117, 
        0.4530, 1.4441, -0.8305, 1.0710, 1.5334, -0.0449, 2.9191, 0.6098, -0.9862, -2.7085, 0.3025, -1.1249, 
        1.7611, -0.2465, -3.6456, 6.9830, -2.9935, 1.8267, 4.4064, -2.3916, -3.9158, 1.3512, 2.5202, 1.2852, 
        3.2265, 6.4176, -0.0813, 1.7326, 0.8177, -2.7931, -0.0284, 0.8253, 4.0288, 3.5701, 1.5738, 0.8842, 
        0.3009, 2.2408, -0.7835, -3.3105, -0.8839, 1.9425, -2.8990, -0.7331, -0.3759, 3.0836, 6.3835, 1.9553, 
        0.4062, -0.0363, 3.0055, 1.0979, 0.1844, 6.0920, 3.8404, 0.2175, -0.4610, 0.1432, 1.6220, 2.7346, 
        -0.4202, -0.7573, -1.3028, 2.8365, 0.2672, -3.0463, 0.1908, 1.9583, 0.1724, 1.0994, 0.8042, 2.4207, 
        0.4834, 2.5901, 0.6185, 0.3583, -4.4728, -4.5594, -1.8307, -0.2266, -2.9704, -1.3782, 2.9457, 1.8377, 
        -1.1333, -1.1150, -1.4150, 1.0182, -0.1075, 0.9680, 0.9003, 1.0736, -2.0466, -0.6486, -0.7987, 2.9844, 
        -3.5261, -3.5699, -3.2701, 3.6460, -3.1201, -1.0229, -4.3332, 0.8850, -1.7237, -3.5283, 2.0279, -0.2298, 
        -1.3765, 5.0892, 2.0514, 1.7043, -3.4574, -4.7777, -1.8056, 2.4708, 0.8078, -2.2598, -0.5852, 2.3781, 
        0.7655, -0.8829, -0.7608, 0.0603, -6.3231, 3.1867, -0.6962, -0.7639, 2.9400, 2.0537, 0.9369, -2.1610, 
        1.5697, 3.4803, -4.8538, -3.6934, -1.6643, 3.6784, 1.4788, -0.5817, 0.4843, 0.0103, 3.5818, 1.8127, 
        -1.9985, 0.8203, 0.1378, -1.7646, -1.4152, 0.1775, -2.2165, 2.7432, 0.6225, -0.6801, 0.7341, -4.0697, 
        -1.7047, 0.9976, -0.2915, 0.3323, -1.9771, -1.9145, -1.1286, 1.3338, 2.7034, -0.2830, 0.2061, -3.2462, 
        0.5850, 3.3116, -2.4449, 0.0233, -1.4594, 0.7555, -0.6157, 1.9526, -0.7311, -3.2438, -5.3270, 0.5860, 
        -2.4052, -0.5961, -0.9542, 4.5710, 1.0878, -0.0899, -0.5805, 2.9781, -2.9248, -4.2599, -1.3502, 2.5306, 
        -0.7941, 2.0391, 1.9217, 1.6581, -3.6575, 2.3901, 4.4842, 1.5723, 2.0937, -0.2509, -1.4180, 2.2248, 
        -4.0398, -0.7022, 5.1260, -1.1617, -1.1231, -2.2006, -2.2827, 1.3601, 3.0837, 2.8782, 3.3522, 0.9931, 
        1.8538, -3.7471, -2.4216, 0.9426, 3.1156, 4.4493, 3.6957, -5.2770, 0.8425, -0.6452, 1.2174, 0.8973, 
        2.3815, 0.4834, 0.2137, 0.4389, -0.0341, -0.6798, -1.0067, -0.8217, 4.1914, -1.8965, 0.3097, 1.9597, 
        -2.9251, -0.5203, -0.1378, -2.6034, 2.5363, 3.0802, 0.9018, -0.3680, -2.8195, -0.5851, -0.7461, -1.0470, 
        2.6217, 5.1276, -1.3651, -2.4921, 2.1107, -1.2979, 4.7461, -4.4931, -2.2073, 2.8237, 0.8693, -1.1607, 
        -0.8038, 4.0140, -2.9121, -0.8535, -4.1051, 0.7200, 1.7818, -0.8540, -1.4924, -3.3105, -3.5946, -3.8303, 
        1.9131, 1.1967, -4.4764, -0.2456, 0.5649, -2.2235, 1.7494, -3.8853, -3.9728, -3.0528, -4.3156, -1.9113, 
        -0.8566, -1.2935, -0.3345, 3.1624, -1.0187, 4.8525, -2.1968, 2.4992, -1.9926, 4.3264, 0.3324, 2.6603, 
        1.0852, -4.2111, -1.9399, -1.6518, 4.5235, 3.3668, -1.0246, -1.4417, -1.1749, -2.8455, 0.1883, -1.1831, 
        -4.0797, 5.4835, -0.3024, -3.2851, -1.3681, 3.1628, 4.2043, -0.8190, -0.0793, -0.6243, 0.1674, 3.1728, 
        -2.5945, 1.3118, -0.6721, 5.3711, -0.0997, 0.5076, 2.2520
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
