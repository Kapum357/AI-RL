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



    // Constantes de offset dentro del vector plano de parametros
    // Sin red neuronal: 169 fuerzas preflop + 13 umbrales tacticos interpretables (cada uno con rango acotado al entrenar).
    internal const int OffsetPreflop = 0;       // 169 clases preflop (13x13)
    internal const int OffsetEscalares = 169;   // 13 umbrales tacticos
    internal const int TotalParametros = 182;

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
    internal static readonly double[] ParametrosBase = new double[182]
    {
        0.5253862967575406, 0.25964417682951624, 0.25964417682951624, 0.3371936618123289, 0.29018933469988495, 0.32914253796931614, 0.34521690411746914, 0.34826600919500034, 0.3608887111982331, 0.439629955300164, 0.439629955300164, 0.5292836010725204, 
        0.548478173900655, 0.17534859645041348, 0.5253862967575406, 0.3210812532910158, 0.41386009160662596, 0.37610292097334297, 0.3598230789433482, 0.3598230789433482, 0.37709754583453076, 0.37709754583453076, 0.4772007675421307, 0.4772007675421307, 
        0.5292836010725204, 0.6100356340423769, 0.19316275289224935, 0.2564337713393628, 0.6135358719039099, 0.4164528498874345, 0.37610292097334297, 0.36145929864306775, 0.36145929864306775, 0.432926418446242, 0.45304656418463224, 0.4780040537089375, 
        0.4780040537089375, 0.5518609566766353, 0.6100356340423769, 0.2779422899920674, 0.2961344293362267, 0.3126003651247463, 0.6754211100264687, 0.43319067264829314, 0.41072794618844083, 0.4268939397799855, 0.432926418446242, 0.45304656418463224, 
        0.4780040537089375, 0.47810897098368, 0.5518609566766353, 0.7441276999861951, 0.23739049428480904, 0.24720894006544725, 0.24720894006544725, 0.365222123449562, 0.6754211100264687, 0.42093524522679926, 0.4636699584457006, 0.48299282213746286, 
        0.48299282213746286, 0.48901009519535665, 0.48901009519535665, 0.5708917184862305, 0.6782922128402151, 0.13561635596653576, 0.16977919460256224, 0.2801825562267689, 0.3432737037901715, 0.42093524522679926, 0.6754211100264687, 0.573514208402998, 
        0.5042087112640092, 0.5042087112640092, 0.5042087112640092, 0.5252588819890762, 0.5718127464697194, 0.7036650906978043, 0.17980780340929026, 0.17980780340929026, 0.2801825562267689, 0.2801825562267689, 0.3276905648317384, 0.355005356942413, 
        0.6842506974934012, 0.5628020403414826, 0.5628020403414826, 0.6175170120293878, 0.6538110884340613, 0.6538110884340613, 0.767973886992367, 0.19242311064254555, 0.2695874448944483, 0.3216769517317254, 0.3505535011422761, 0.3505535011422761, 
        0.4391916794996301, 0.47690204994064733, 0.7491139330539496, 0.652290004579956, 0.6562662190595181, 0.6755077912130096, 0.7558432093303955, 0.7782132281369526, 0.2765745972388976, 0.2765745972388976, 0.3216769517317254, 0.3505535011422761, 
        0.3505535011422761, 0.4391916794996301, 0.49055851343070295, 0.587674312234477, 0.7491139330539496, 0.6562662190595181, 0.7197360334489104, 0.7558432093303955, 0.8472464216552655, 0.29828578991602556, 0.29828578991602556, 0.3322224976544062, 
        0.384076996116115, 0.384076996116115, 0.4391916794996301, 0.49055851343070295, 0.587674312234477, 0.615335125822716, 0.7792368591337596, 0.7681775402621035, 0.7787016699999145, 0.8472464216552655, 0.3567565143800767, 0.3567565143800767, 
        0.39991233259322656, 0.45573676371281724, 0.45573676371281724, 0.49700471473216, 0.554911238738058, 0.6394244977032743, 0.6401782706226933, 0.7626944050168776, 0.9383815295449094, 0.8248206089670109, 0.9311411978015754, 0.3923605646612043, 
        0.39918345253546583, 0.5027365177674517, 0.514948766438925, 0.5339482166091953, 0.5339482166091953, 0.6176334667952441, 0.6394244977032743, 0.6919227062411, 0.7626944050168776, 0.7626944050168776, 0.9442230542131992, 0.9311411978015754, 
        0.5318884541849833, 0.5318884541849833, 0.6043205429223251, 0.6492102686021421, 0.5782404874291461, 0.6551280105111277, 0.6551280105111277, 0.6551280105111277, 0.762259081960613, 0.8197485385564175, 0.8197485385564175, 0.8828901200191748, 
        0.9759043695421487, 0.6627597710168966, 0.301675944145271, 0.6969276806532466, 0.05577683229358762, 0.4372634975597078, 0.004463935461870086, 0.6492181202466629, 0.3798253765883588, 0.08420155446661484, 0.03306907899511421, 0.04564195924513535, 
        0.06145488549490502, 0.03260185433525361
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

            double potOddsEfectivas = 0.0;
            if (o.ToCall > 0)
            {
                int apuestasRestantesCap = Math.Max(0, o.MaxBetsPerStreet - o.BetsThisStreet);
                double probGuerra = Clamp01((agresionAgresor - 0.22) * 0.65 * Math.Min(2, rivalesActivos));
                double sobrecosto = apuestasRestantesCap > 0 ? o.BetSize * 0.35 * probGuerra * Math.Min(2, apuestasRestantesCap) : 0.0;
                double costoEfectivo = o.ToCall + sobrecosto;
                double boteEfectivo = o.Pot + costoEfectivo;
                potOddsEfectivas = boteEfectivo <= 0.0 ? 0.0 : Clamp01(costoEfectivo / boteEfectivo);
            }


            // 6. Seleccion de accion postflop y fold equity
            double equidadMediaNeutral = 1.0 / (rivalesActivos + 1.0);
            double umbralRaise = Math.Max(_p[OffsetEscalares + 7], equidadMediaNeutral + _p[OffsetEscalares + 8]);
            if (vpipAgresor > 0.45 && agresionAgresor < 0.28) umbralRaise -= 0.03;
            bool contraManiaco = agresionAgresor > 0.54;
            if (contraManiaco && o.BetsThisStreet >= 2) umbralRaise += 0.05;

            double ajusteCallZonaSegura = 0.0;
            if (enZonaSeguraFinal) { umbralRaise += 0.08; ajusteCallZonaSegura = -0.03; }
            else if (necesitaRemontar) umbralRaise -= 0.04;

            if (!o.IsFacingBet && o.CanRaise)
            {
                if (equidadEfectiva >= umbralRaise) return ActionType.RAISE;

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

            if (o.CanRaise && equidadEfectiva >= umbralRaise + 0.05 * o.BetsThisStreet) return ActionType.RAISE;
            if (o.ToCall == 0) return ActionType.CALL;

            double bonoBluffCatch = contraManiaco ? _p[OffsetEscalares + 9] : (agresionAgresor > 0.42 ? _p[OffsetEscalares + 10] : 0.0);
            double bonoImpliedOdds = 0.0;
            if (o.Street == Street.Flop && potencialDraws >= 0.07) bonoImpliedOdds = _p[OffsetEscalares + 11];
            else if (o.Street == Street.Turn && potencialDraws >= 0.05) bonoImpliedOdds = _p[OffsetEscalares + 12];

            if (equidadEfectiva + bonoBluffCatch + bonoImpliedOdds + ajusteCallZonaSegura >= potOddsEfectivas) return ActionType.CALL;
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
    private static int ClampInt(int v, int min, int max) => v < min ? min : (v > max ? max : v);
}