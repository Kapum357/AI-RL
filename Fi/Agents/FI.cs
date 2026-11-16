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
        0.5871, -3.6407, 1.2628, 1.5745, -0.8041, 1.2901, 1.0750, 0.0472, -3.8689, -0.1828, 1.7226, 0.2604, 
        4.0234, -0.4427, 0.7411, 0.3707, -2.3425, 0.0586, 2.6081, 1.6971, 0.8985, -2.6246, 0.2231, -3.8030, 
        2.2763, 1.6001, -1.7432, -4.2284, -0.8292, 5.4292, 1.9901, -2.6648, 1.9540, -0.1537, 3.3772, 1.0582, 
        1.8347, 1.4546, 0.9444, -3.6212, 1.4529, 6.6537, 1.8614, 3.3083, 4.4211, -0.6550, 1.7538, 1.2573, 
        2.7649, 0.4128, 1.5454, 0.1209, 1.8028, 1.6961, -1.5753, 3.5754, 1.0026, 0.3287, -1.8452, -3.0169, 
        -2.9349, -1.7687, -1.6608, 1.3289, -4.1711, 1.0170, 3.5308, 3.1417, 1.3696, 3.8210, 0.3858, 0.8634, 
        2.4298, 1.0516, 2.3530, -4.6631, 2.0800, -2.6549, -0.4967, 2.3722, -1.5127, 4.2513, -2.1066, -3.7565, 
        1.1953, -0.4462, -2.2253, 0.0581, 0.7891, 0.1738, 3.8906, -0.4089, 1.0063, -0.1133, -1.1176, 0.2812, 
        0.8717, -0.2155, -1.6684, 0.8538, 0.7139, 0.9257, 2.6774, 0.6276, -0.0780, -1.9874, 0.4630, -1.5059, 
        2.6207, -0.6705, -3.3651, 7.5238, -2.9226, 1.1772, 3.6766, -1.3535, -4.1255, 1.8813, 2.2406, 0.4694, 
        4.0620, 4.5373, -0.0592, 2.5750, 1.2695, -1.9438, 0.0286, -0.0475, 3.4149, 3.5254, 3.0606, 1.1685, 
        0.6811, 1.1531, -0.6377, -3.1141, -0.9391, 0.4377, -2.9116, -0.7342, 0.9032, 1.9618, 5.3681, 1.3506, 
        -0.4235, -0.7384, 2.5265, 2.9192, 0.7128, 6.0789, 3.3342, 0.1832, 0.3860, 0.1672, 1.7491, 2.7429, 
        -0.6063, -1.0324, -1.9366, 1.7383, -0.5018, -3.8496, 1.1453, 2.2053, 0.6339, 0.6286, -0.1801, 1.9629, 
        -0.1517, 2.6401, 0.1067, 0.4682, -3.0169, -4.1292, -1.4327, -0.5331, -1.1093, -1.6544, 2.3242, 1.6038, 
        -0.0288, -0.9286, -2.3434, 1.3355, -0.1271, 0.3952, -0.0258, 1.5055, -1.8311, -1.9455, 0.8331, 2.7220, 
        -3.6620, -3.3549, -3.6048, 4.0940, -3.2426, -1.1796, -3.0811, 1.5628, -0.5228, -3.3955, 0.6260, -0.5262, 
        -2.1852, 5.4762, 2.1080, 1.6188, -2.9080, -5.0045, -2.8311, 2.4527, 0.6080, -1.9098, -1.0128, 2.2719, 
        0.6654, -0.9850, -1.0950, -0.7601, -5.2996, 2.3476, -1.1364, -0.1322, 3.2342, 1.2431, 1.3013, -2.2658, 
        2.2562, 3.0026, -3.1403, -1.9509, -0.2412, 1.6152, 0.2642, 0.0795, 0.6845, -0.1006, 2.5917, 0.7968, 
        -1.7244, 1.3017, 1.3472, -0.9922, -0.2201, 1.9055, -1.5470, 3.3506, 0.6198, 0.6171, 0.1481, -3.9735, 
        -1.9589, 0.1103, -1.4255, 1.5212, -2.1979, -1.2021, -1.5049, 0.4396, 1.9866, 0.4246, 0.8619, -2.9369, 
        0.4911, 2.0653, -1.6313, 0.9302, -2.2783, 1.3390, -0.7150, 2.2134, -0.3955, -3.6070, -5.7246, 0.4611, 
        -1.6216, -0.0514, -1.3934, 3.0228, 1.0721, -1.5487, -1.4513, 2.3595, -2.9904, -3.8464, -0.5489, 3.2886, 
        -1.1260, 1.2966, 0.8653, 2.3034, -2.6427, 2.0461, 4.0712, 1.9665, 2.5327, 0.2067, -1.3691, 2.4067, 
        -3.5825, 0.1908, 5.4502, -0.6595, -0.3772, -1.4734, -2.1621, 0.9303, 3.4128, 1.6385, 2.9814, -0.4102, 
        1.8990, -4.3332, -2.0529, 0.9902, 2.6833, 5.2758, 3.2672, -4.7817, 0.4762, -0.8247, -0.3882, 1.4283, 
        1.2026, -0.3796, 0.7451, 0.9447, 1.1976, -0.9360, -1.0927, -1.2443, 3.9318, -1.8932, 0.6629, 2.2173, 
        -3.2144, -0.8578, 0.5191, -2.0130, 3.4053, 2.3168, 1.2488, -0.6791, -2.9986, -0.4087, -0.4708, -0.4361, 
        2.6140, 5.3208, -1.3990, -2.3593, 1.1563, -0.9280, 4.5752, -4.0015, -1.4053, 2.9082, 0.2453, -1.2919, 
        -1.2477, 4.5437, -3.2293, 0.2585, -2.9656, 0.8453, 1.3691, -0.2962, -1.4671, -1.9095, -3.8335, -4.1004, 
        2.3804, 1.5283, -4.0681, -0.2701, 0.2847, -0.6787, 2.3414, -3.5517, -3.9813, -2.6511, -3.4518, -1.5403, 
        0.6819, -1.7054, -1.3670, 3.6298, -0.9720, 3.3335, -2.2363, 2.7115, -1.7171, 3.8383, 0.3284, 3.3704, 
        2.0438, -3.9422, -1.0244, -1.7684, 4.8075, 2.6344, -1.7419, -1.6583, -0.5822, -2.9913, 0.5519, -0.8022, 
        -4.2443, 3.7960, -0.3419, -3.0427, -0.2469, 2.7710, 3.5639, 0.4139, 0.2037, -0.4040, 0.1797, 1.3411, 
        -2.7608, 0.4978, -0.2179, 5.7268, -0.0040, -0.4631, 3.0049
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
