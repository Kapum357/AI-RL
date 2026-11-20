using System;
using System.Collections.Generic;
using System.Diagnostics;
using AgentsPoker.Core;

/// <summary>
/// Agente de Limit Hold'em basado en SO-ISMCTS (Information Set Monte Carlo Tree Search).
///
/// Capas (cada una se puede apagar con <see cref="Version"/> para medir su aporte):
///   1  Monte Carlo: equity contra rangos de los rivales (determinización bayesiana) + pot odds.
///   2  ISMCTS: búsqueda en árbol sobre las acciones de apuesta; los rivales juegan con un modelo estocástico.
///   3  Red neuronal (MLP 27-24-1): estima la fuerza de una mano postflop en ~1 µs; la usa el modelo de rivales.
///   4  Contexto de torneo: la recompensa de la búsqueda es P(clasificar), no fichas. (Versión de entrega.)
///
/// Nombre registrado en el torneo: PokerDaemon (clase = archivo = nombre del formulario).
/// </summary>
public sealed class PokerDaemon : IPokerAgent, IHandObserver
{
    // ------------------------------------------------------------------ parámetros
    /// <summary>1 = MC + pot odds, 2 = ISMCTS, 3 = + red neuronal, 4 = + contexto de torneo (entrega).</summary>
    public int Version = 4;
    /// <summary>Tiempo de búsqueda por decisión. La Arena (Mono) es más lenta: 180 ms deja margen bajo 300/1000 ms.</summary>
    public int PresupuestoMs = 180;
    /// <summary>Tope de iteraciones (el laboratorio lo baja para jugar miles de mesas rápido).</summary>
    public int MaxIteraciones = 30000;
    /// <summary>Diagnóstico: estadísticas de la raíz en la última búsqueda (visitas y valor medio por acción).</summary>
    public string UltimaRaiz = "";

    private const int TamPool = 64;

    // ------------------------------------------------------------------ parámetros entrenables
    // Layout: [0] KExploracion (UCB1) | [1] FactorSigma (utilidad de torneo) | [2..10] Modelo de rivales
    //         {tB pre, tR pre, tC pre, tB post, tR post, tC post, pendiente pot odds, τ pre, τ post}.
    // Rangos lógicos en Entrenamiento/RangosPokerDaemon.cs. NO son entrenables: PresupuestoMs, Preflop169 ni la MLP.
    internal const int TotalParametros = 11;
    internal const int OffsetModelo = 2;
    internal const int NModelo = 9;

    // <AUTO-PESOS>
    // Region autogenerada por el laboratorio de entrenamiento. No editar a mano.
    internal static readonly double[] ParametrosBase = new double[11]
    {
        0.5, 1, 0.66, 0.67, 0.54, 0.86, 0.73, 0.01, 0.6, 0.03, 0.13
    };
    // </AUTO-PESOS>

    // Ajustes (probados en el laboratorio; los valores por defecto son los de la entrega).
    public double KExploracion;          // constante UCB (rango de recompensas). Lab: 0.5 > 0.25 (+1.9 pts, 2000 mesas)
    public double FactorSigma;           // <1: más centrado en el puesto; >1: más parecido a maximizar fichas
    private readonly double[] _modelo;   // modelo de rivales de ESTA instancia (9 valores, ver Politica)
    private readonly int _iteracionesFijas; // > 0: búsqueda de tamaño fijo sin reloj (laboratorio); 0 = reloj real

    public PokerDaemon() : this(ParametrosBase, 0) { }

    /// <summary>Constructor del laboratorio: parámetros propios y, opcionalmente, iteraciones fijas (sin reloj).</summary>
    internal PokerDaemon(double[] parametros, int iteracionesFijas = 0)
    {
        var p = parametros != null && parametros.Length == TotalParametros ? parametros : ParametrosBase;
        KExploracion = p[0];
        FactorSigma = p[1];
        _modelo = new double[NModelo];
        Array.Copy(p, OffsetModelo, _modelo, 0, NModelo);
        _iteracionesFijas = Math.Max(0, iteracionesFijas);
        if (_iteracionesFijas > 0) MaxIteraciones = _iteracionesFijas;
    }
    public bool PreflopMC = false;       // preflop con la regla de V1 (Monte Carlo + pot odds) en vez de búsqueda
    public bool RolloutPropio = false;   // fuera del árbol, YO juego por equity vs pot odds (no como el modelo de rivales)
    public bool ElegirPorMedia = false;  // acción final = mejor valor medio (no la más visitada)
    private const double SigmaMano = 160;    // desviación típica del neto de un jugador por mano (lab: 163 fichas)
    private readonly Random _rng = new Random(12345);

    // ------------------------------------------------------------------ perfiles de rivales (OnHandEnd)
    private sealed class Perfil
    {
        public int Manos, ManosJugadas, Subidas, Acciones;
        // Promedios bayesianos con 10 manos "virtuales" de un jugador típico: estables con pocos datos.
        public double Vpip => (ManosJugadas + 3.0) / (Manos + 10.0);
        public double Agresion => (Subidas + 2.5) / (Acciones + 10.0);
    }
    private readonly Dictionary<string, Perfil> _perfiles = new Dictionary<string, Perfil>();

    public void Initialize(string agentName) { }

    public void OnHandEnd(HandSummary s)
    {
        for (int seat = 0; seat < s.PlayerNames.Count; seat++)
        {
            if (seat == s.MySeat || s.StacksBefore[seat] == 0) continue;
            if (!_perfiles.TryGetValue(s.PlayerNames[seat], out var p)) _perfiles[s.PlayerNames[seat]] = p = new Perfil();
            p.Manos++;
            bool jugo = false;
            foreach (var a in s.Actions)
            {
                if (a.Seat != seat || a.Kind == ActionKind.SmallBlind || a.Kind == ActionKind.BigBlind) continue;
                p.Acciones++;
                if (a.Kind == ActionKind.Bet || a.Kind == ActionKind.Raise) p.Subidas++;
                if (a.Street == Street.Preflop && (a.Kind == ActionKind.Call || a.Kind == ActionKind.Raise)) jugo = true;
            }
            if (jugo) p.ManosJugadas++;
        }
    }

    // ------------------------------------------------------------------ decisión
    public ActionType GetAction(PlayerObservation o)
    {
        try
        {
            var reloj = Stopwatch.StartNew();
            var ctx = new Contexto(this, o);
            ctx.ConstruirRangos(reloj);
            if (Version <= 1 || (PreflopMC && o.Board.Count == 0)) return ctx.DecidirMonteCarlo(reloj);
            return ctx.DecidirIsmcts(reloj);
        }
        catch
        {
            return ActionType.CALL; // check si es gratis; si no, pagar una apuesta (barato en Limit)
        }
    }

    // ================================================================== fuerza de una mano
    // Fuerza = equity estimada contra UNA mano aleatoria. Preflop: tabla 169 (Monte Carlo offline).
    // Postflop: red neuronal (Version >= 3) o regla por categoría (Version <= 2).
    private static readonly Card[] Mazo = CrearMazo();
    private static Card[] CrearMazo() { var m = new Card[52]; for (int i = 0; i < 52; i++) m[i] = new Card(i); return m; }

    /// <summary>Valor HandEvaluator de 2 cartas propias + las primeras nBoard del board, sin asignar memoria.</summary>
    public static int Evaluar(int c0, int c1, Card[] board, int nBoard)
    {
        Span<Card> buf = stackalloc Card[7];
        buf[0] = Mazo[c0]; buf[1] = Mazo[c1];
        for (int i = 0; i < nBoard; i++) buf[2 + i] = board[i];
        return HandEvaluator.EvaluateSpan(buf.Slice(0, nBoard + 2));
    }

    /// <summary>Índice 0..168 de la mano inicial: pares en la diagonal, suited arriba (hi*13+lo), offsuit abajo.</summary>
    public static int Indice169(int c0, int c1)
    {
        int r0 = c0 / 4, r1 = c1 / 4;
        int hi = Math.Max(r0, r1), lo = Math.Min(r0, r1);
        bool suited = c0 % 4 == c1 % 4;
        return suited ? hi * 13 + lo : lo * 13 + hi;
    }

    private double Fuerza(int c0, int c1, Card[] board, int nBoard)
    {
        if (nBoard == 0) return Preflop169[Indice169(c0, c1)];
        int v = Evaluar(c0, c1, board, nBoard);
        if (Version >= 3) return RedNeuronal(c0, c1, board, nBoard, v);
        return FuerzaPorCategoria(v);
    }

    /// <summary>Regla simple (sin aprendizaje): base por categoría + posición dentro de la categoría.</summary>
    public static double FuerzaPorCategoria(int valor)
    {
        int ec = HandEvaluator.ToEquivalenceClass(valor); // 1 = escalera real ... 7462 = 7-5-4-3-2
        if (ec > 6185) return 0.15 + 0.25 * (7462 - ec) / 1277.0; // carta alta
        if (ec > 3325) return 0.45 + 0.30 * (6185 - ec) / 2860.0; // pareja
        if (ec > 2467) return 0.80;  // doble pareja
        if (ec > 1609) return 0.87;  // trío
        if (ec > 1599) return 0.91;  // escalera
        if (ec > 322) return 0.94;   // color
        if (ec > 166) return 0.97;   // full
        return 0.99;                 // póker / escalera de color
    }

    public const int NRasgos = 27;

    /// <summary>Rasgos (features) de la red. Público para que el laboratorio entrene con exactamente lo mismo.</summary>
    public static void Rasgos(int c0, int c1, Card[] board, int nBoard, int valor, double[] x)
    {
        Array.Clear(x, 0, NRasgos);
        x[nBoard - 3] = 1;                                   // 0-2 calle
        x[3 + (int)HandEvaluator.GetCategory(valor)] = 1;    // 3-11 categoría
        x[12] = (7462 - HandEvaluator.ToEquivalenceClass(valor)) / 7461.0;
        int r0 = c0 / 4 + 2, r1 = c1 / 4 + 2, hi = Math.Max(r0, r1), lo = Math.Min(r0, r1);
        x[13] = hi / 14.0; x[14] = lo / 14.0; x[15] = r0 == r1 ? 1 : 0; x[16] = c0 % 4 == c1 % 4 ? 1 : 0;

        int maxB = 0, paresB = 0;
        Span<int> cuentaRango = stackalloc int[15]; Span<int> cuentaPaloB = stackalloc int[4];
        for (int i = 0; i < nBoard; i++)
        {
            int r = board[i].Rank; if (r > maxB) maxB = r;
            if (cuentaRango[r]++ == 1) paresB++;
            cuentaPaloB[(int)board[i].Suit]++;
        }
        int maxPaloB = Math.Max(Math.Max(cuentaPaloB[0], cuentaPaloB[1]), Math.Max(cuentaPaloB[2], cuentaPaloB[3]));
        x[17] = maxB / 14.0; x[18] = paresB / 2.0; x[19] = maxPaloB / 5.0;
        x[20] = (r0 == maxB || r1 == maxB) ? 1 : 0;                 // pareja máxima
        x[21] = (r0 == r1 && r0 > maxB) ? 1 : 0;                    // overpair
        x[22] = ((cuentaRango[r0] > 0 ? 1 : 0) + (cuentaRango[r1] > 0 ? 1 : 0)) / 2.0; // cartas propias que ligan

        // Proyecto de color: palo de mis cartas con más cartas en total.
        int mejorPalo = 0;
        for (int s = 0; s < 4; s++)
        {
            if (c0 % 4 != s && c1 % 4 != s) continue;
            int n = cuentaPaloB[s] + (c0 % 4 == s ? 1 : 0) + (c1 % 4 == s ? 1 : 0);
            if (n > mejorPalo) mejorPalo = n;
        }
        x[23] = mejorPalo / 5.0; x[24] = mejorPalo == 4 ? 1 : 0;

        // Proyecto de escalera: máximo de rangos distintos en una ventana de 5 que contenga una carta mía.
        cuentaRango[r0]++; cuentaRango[r1]++;
        int mejorVentana = 0;
        for (int ini = 1; ini <= 10; ini++) // ventana [ini, ini+4], rango 1 = As bajo
        {
            int n = 0; bool mia = false;
            for (int r = ini; r < ini + 5; r++)
            {
                int rr = r == 1 ? 14 : r;
                if (cuentaRango[rr] > 0) n++;
                if (rr == r0 || rr == r1) mia = true;
            }
            if (mia && n > mejorVentana) mejorVentana = n;
        }
        x[25] = mejorVentana / 5.0; x[26] = mejorVentana == 4 ? 1 : 0;
    }

    private readonly double[] _x = new double[NRasgos];
    private readonly double[] _h = new double[NOcultas];

    private double RedNeuronal(int c0, int c1, Card[] board, int nBoard, int valor)
    {
        Rasgos(c0, c1, board, nBoard, valor, _x);
        return EvaluarRed(_x, _h);
    }

    /// <summary>MLP: 27 entradas -> 24 ReLU -> 1 sigmoide. Pesos entrenados offline (Laboratorio, comando "red").</summary>
    public static double EvaluarRed(double[] x, double[] h)
    {
        for (int j = 0; j < NOcultas; j++)
        {
            double z = B1[j];
            int off = j * NRasgos;
            for (int i = 0; i < NRasgos; i++) z += W1[off + i] * x[i];
            h[j] = z > 0 ? z : 0;
        }
        double y = B2;
        for (int j = 0; j < NOcultas; j++) y += W2[j] * h[j];
        return 1.0 / (1.0 + Math.Exp(-y));
    }

    // ================================================================== modelo de rivales
    // P(acción | fuerza, ¿enfrenta apuesta?, pot odds, perfil). Umbrales suaves (sigmoides).
    private static double Sig(double z) => 1.0 / (1.0 + Math.Exp(-z));
    // Modelo de entrega (ajustado a Heuristic por máxima verosimilitud): ParametrosBase[2..10].
    private static readonly double[] Modelo = CopiarModelo(ParametrosBase);
    private static double[] CopiarModelo(double[] p) { var m = new double[NModelo]; Array.Copy(p, OffsetModelo, m, 0, NModelo); return m; }

    /// <summary>
    /// Devuelve (pFold, pCall, pRaise). Modelo = {tB, tR, tC} preflop, {tB, tR, tC, pendiente pot odds} postflop, {τ pre, τ post}.
    /// Los umbrales se AJUSTAN por máxima verosimilitud a decisiones reales (Laboratorio, comando "modelo").
    /// </summary>
    public static void Politica(double s, bool preflop, bool enfrenta, double potOdds, double dVpip, double dAgr,
                                out double pf, out double pc, out double pr)
        => Politica(Modelo, s, preflop, enfrenta, potOdds, dVpip, dAgr, out pf, out pc, out pr);

    /// <summary>Igual que <see cref="Politica(double, bool, bool, double, double, double, out double, out double, out double)"/> con un modelo explícito.</summary>
    public static void Politica(double[] m, double s, bool preflop, bool enfrenta, double potOdds, double dVpip, double dAgr,
                                out double pf, out double pc, out double pr)
    {
        double tau = preflop ? m[7] : m[8];
        double tB = (preflop ? m[0] : m[3]) - 0.5 * dAgr;                    // apostar si nadie apostó
        double tR = (preflop ? m[1] : m[4]) - 0.5 * dAgr;                    // subir una apuesta
        double tC = (preflop ? m[2] : m[5] + m[6] * potOdds) - 0.6 * dVpip;  // seguir
        if (!enfrenta) { pf = 0; pr = Sig((s - tB) / tau); pc = 1 - pr; return; }
        pr = Sig((s - tR) / tau);
        double cont = Math.Max(pr, Sig((s - tC) / tau));
        pc = cont - pr; pf = 1 - cont;
    }

    /// <summary>Fuerza con la red (para el laboratorio).</summary>
    public double FuerzaRed(int c0, int c1, Card[] board, int nBoard) { int v = Version; Version = 3; try { return Fuerza(c0, c1, board, nBoard); } finally { Version = v; } }

    // ================================================================== estado de la mano + búsqueda
    /// <summary>Todo lo necesario para decidir una acción: estado público, rangos y simulador.</summary>
    private sealed class Contexto
    {
        private readonly PokerDaemon _a;
        private readonly PlayerObservation _o;
        private readonly int _n, _yo, _boton, _calle0, _nBoard0;
        private readonly bool[] _activo0, _allIn0, _actuo0;
        private readonly int[] _stack0, _cCalle0, _cMano0;
        private readonly int _apuestaActual0, _apuestas0, _bote0;
        private readonly double[] _dVpip, _dAgr;
        private readonly int[] _mano = new int[2];
        private readonly int _q, _manosTrasEsta;
        private readonly int[][] _pool;     // por asiento: TamPool manos (c0*52+c1)
        private readonly bool[] _usadas0 = new bool[52];

        public Contexto(PokerDaemon a, PlayerObservation o)
        {
            _a = a; _o = o;
            _n = o.Players.Count; _yo = o.Seat; _boton = o.ButtonSeat;
            _nBoard0 = o.Board.Count;
            _calle0 = _nBoard0 == 0 ? 0 : _nBoard0 - 2;
            _activo0 = new bool[_n]; _allIn0 = new bool[_n]; _actuo0 = new bool[_n];
            _stack0 = new int[_n]; _cCalle0 = new int[_n]; _cMano0 = new int[_n];
            _dVpip = new double[_n]; _dAgr = new double[_n];
            for (int i = 0; i < _n; i++)
            {
                var p = o.Players[i];
                _activo0[i] = p.IsActive; _allIn0[i] = p.IsAllIn;
                _stack0[i] = p.Stack; _cCalle0[i] = p.CommittedThisStreet; _cMano0[i] = p.CommittedThisHand;
                if (i != _yo && a._perfiles.TryGetValue(p.Name, out var pf))
                {
                    _dVpip[i] = Math.Max(-0.2, Math.Min(0.3, pf.Vpip - 0.3));
                    _dAgr[i] = Math.Max(-0.2, Math.Min(0.3, pf.Agresion - 0.25));
                }
            }
            foreach (var r in o.ActionHistory)
                if (r.Street == o.Street && r.Kind != ActionKind.SmallBlind && r.Kind != ActionKind.BigBlind) _actuo0[r.Seat] = true;
            _apuestaActual0 = o.CurrentBet; _apuestas0 = o.BetsThisStreet; _bote0 = o.Pot;
            _mano[0] = o.HoleCards[0].Index; _mano[1] = o.HoleCards[1].Index;
            _usadas0[_mano[0]] = _usadas0[_mano[1]] = true;
            for (int i = 0; i < _nBoard0; i++) _usadas0[o.Board[i].Index] = true;

            var m = o.Match;
            int jugadores = 0; for (int i = 0; i < _n; i++) if (_stack0[i] + _cMano0[i] > 0) jugadores++;
            _q = m.QualifyingSpots > 0 ? m.QualifyingSpots : Math.Max(1, jugadores / 2);
            _manosTrasEsta = m.HasHandLimit ? Math.Max(0, m.HandsRemaining - 1) : 1000;
            _pool = new int[_n][];
        }

        // ------------------------------------------------ rangos (determinización bayesiana)
        /// <summary>
        /// Para cada rival activo, muestrea manos y las acepta con probabilidad = P(sus acciones de esta mano | mano)
        /// según el modelo. Así, quien subió tiene manos más fuertes en las simulaciones (muestreo por rechazo).
        /// </summary>
        public void ConstruirRangos(Stopwatch reloj)
        {
            var board = new Card[5];
            for (int i = 0; i < _nBoard0; i++) board[i] = _o.Board[i];
            var libres = new List<int>(52);
            for (int c = 0; c < 52; c++) if (!_usadas0[c]) libres.Add(c);

            for (int s = 0; s < _n; s++)
            {
                if (s == _yo || !_activo0[s]) continue;
                var acciones = new List<ActionRecord>();
                foreach (var r in _o.ActionHistory)
                    if (r.Seat == s && r.Kind != ActionKind.SmallBlind && r.Kind != ActionKind.BigBlind) acciones.Add(r);

                var pool = new int[TamPool];
                int llenas = 0, intentos = 0;
                while (llenas < TamPool)
                {
                    int i0 = _a._rng.Next(libres.Count), i1 = _a._rng.Next(libres.Count - 1);
                    if (i1 >= i0) i1++;
                    int c0 = libres[i0], c1 = libres[i1];
                    // Tras muchos intentos (rango muy estrecho o poco tiempo) se acepta sin filtrar.
                    bool forzar = ++intentos > TamPool * 40 || (_a._iteracionesFijas == 0 && reloj.ElapsedMilliseconds > _a.PresupuestoMs / 4);
                    if (!forzar && _a._rng.NextDouble() > Verosimilitud(s, c0, c1, acciones, board)) continue;
                    pool[llenas++] = c0 * 52 + c1;
                }
                _pool[s] = pool;
            }
        }

        private double Verosimilitud(int s, int c0, int c1, List<ActionRecord> acciones, Card[] board)
        {
            double l = 1;
            int calleCache = -1; double f = 0;
            foreach (var r in acciones)
            {
                int calle = (int)r.Street;
                if (calle != calleCache) { calleCache = calle; f = _a.Fuerza(c0, c1, board, calle == 0 ? 0 : calle + 2); }
                bool enfrenta = r.Kind == ActionKind.Call || r.Kind == ActionKind.Raise || r.Kind == ActionKind.Fold;
                Politica(_a._modelo, f, calle == 0, enfrenta, 0.3, _dVpip[s], _dAgr[s], out double pf, out double pc, out double pr);
                double p = r.Kind == ActionKind.Raise || r.Kind == ActionKind.Bet ? pr
                         : r.Kind == ActionKind.Fold ? pf : pc;
                l *= Math.Max(p, 0.02); // piso: el modelo puede equivocarse
            }
            return l;
        }

        // ------------------------------------------------ determinización de una iteración
        private readonly int[] _cartas = new int[20];   // cartas de cada asiento (2*seat)
        private readonly Card[] _board = new Card[5];
        private readonly bool[] _usadas = new bool[52];

        private void Determinizar()
        {
            Array.Copy(_usadas0, _usadas, 52);
            _cartas[2 * _yo] = _mano[0]; _cartas[2 * _yo + 1] = _mano[1];
            for (int s = 0; s < _n; s++)
            {
                if (s == _yo || !_activo0[s]) continue;
                int c0 = -1, c1 = -1;
                for (int t = 0; t < 8 && c0 < 0; t++)
                {
                    int h = _pool[s][_a._rng.Next(TamPool)];
                    if (!_usadas[h / 52] && !_usadas[h % 52]) { c0 = h / 52; c1 = h % 52; }
                }
                if (c0 < 0) { c0 = CartaLibre(); _usadas[c0] = true; c1 = CartaLibre(); }
                _usadas[c0] = _usadas[c1] = true;
                _cartas[2 * s] = c0; _cartas[2 * s + 1] = c1;
            }
            for (int i = 0; i < _nBoard0; i++) _board[i] = _o.Board[i];
            for (int i = _nBoard0; i < 5; i++) { int c = CartaLibre(); _usadas[c] = true; _board[i] = Mazo[c]; }
        }

        private int CartaLibre()
        {
            int c;
            do c = _a._rng.Next(52); while (_usadas[c]);
            return c;
        }

        /// <summary>Equity real en la determinización actual (0..1, empates repartidos), board completo.</summary>
        private int ResultadoShowdown(bool[] activo, out int ganadores, int[] valores)
        {
            int mejor = int.MinValue; ganadores = 0;
            for (int s = 0; s < _n; s++)
            {
                if (!activo[s]) continue;
                int v = Evaluar(_cartas[2 * s], _cartas[2 * s + 1], _board, 5);
                valores[s] = v;
                if (v > mejor) { mejor = v; ganadores = 1; } else if (v == mejor) ganadores++;
            }
            return mejor;
        }

        // ------------------------------------------------ Versión 1: Monte Carlo + pot odds
        public ActionType DecidirMonteCarlo(Stopwatch reloj)
        {
            var valores = new int[_n];
            double puntos = 0; int sims = 0;
            while (sims < _a.MaxIteraciones && (_a._iteracionesFijas > 0 || (sims & 15) != 0 || reloj.ElapsedMilliseconds < _a.PresupuestoMs))
            {
                Determinizar();
                int mejor = ResultadoShowdown(_activo0, out int g, valores);
                if (valores[_yo] == mejor) puntos += 1.0 / g;
                sims++;
            }
            double eq = sims == 0 ? 0.5 : puntos / sims;
            int rivales = 0; for (int s = 0; s < _n; s++) if (_activo0[s] && s != _yo) rivales++;
            // Subir si la equity supera la parte justa del bote con margen; pagar si supera las pot odds.
            if (_o.CanRaise && eq > Math.Min(0.75, 1.5 / (rivales + 1))) return ActionType.RAISE;
            if (_o.ToCall == 0 || eq >= _o.PotOdds) return ActionType.CALL;
            return ActionType.FOLD;
        }

        // ------------------------------------------------ Versión 2+: SO-ISMCTS
        /// <summary>Nodo del árbol (open-loop: identificado por la secuencia de acciones, no por las cartas).</summary>
        private sealed class Nodo
        {
            public readonly Nodo[] Hijo = new Nodo[3];
            public readonly int[] N = new int[3];
            public readonly double[] W = new double[3];
            public int Total;
        }

        // Estado simulado (se copia del inicial en cada iteración).
        private readonly bool[] _activo = new bool[10], _allIn = new bool[10], _actuo = new bool[10];
        private readonly int[] _cCalle = new int[10], _pagado = new int[10], _gana = new int[10], _valores = new int[10];
        private readonly double[] _fuerza = new double[10];
        private int _apuesta, _apuestas, _calle, _bote, _turno, _activos, _calleFuerza;

        private static readonly int[] TamApuesta = { 20, 20, 40, 40 };

        private void Reiniciar()
        {
            _activos = 0;
            for (int s = 0; s < _n; s++)
            {
                _activo[s] = _activo0[s]; _allIn[s] = _allIn0[s]; _actuo[s] = _actuo0[s];
                _cCalle[s] = _cCalle0[s]; _pagado[s] = 0; _gana[s] = 0;
                if (_activo[s]) _activos++;
            }
            _apuesta = _apuestaActual0; _apuestas = _apuestas0; _calle = _calle0; _bote = _bote0;
            _turno = _yo; _calleFuerza = -1;
        }

        private bool DebeActuar(int s) => _activo[s] && !_allIn[s] && (!_actuo[s] || _cCalle[s] < _apuesta);

        /// <summary>Aplica la acción del jugador en turno y avanza. Devuelve false si la mano terminó.</summary>
        private bool Aplicar(int accion)
        {
            int s = _turno;
            if (accion == 0 && _cCalle[s] < _apuesta)
            {
                _activo[s] = false;
                if (--_activos == 1) return false;
            }
            else
            {
                if (accion == 2 && _apuestas < 4) { _apuesta += TamApuesta[_calle]; _apuestas++; }
                int paga = _apuesta - _cCalle[s];
                _cCalle[s] += paga; _pagado[s] += paga; _bote += paga;
            }
            _actuo[s] = true;
            for (int k = 1; k <= _n; k++)
            {
                int t = (s + k) % _n;
                if (DebeActuar(t)) { _turno = t; return true; }
            }
            // Fin de la calle.
            if (++_calle == 4) return false;
            _apuesta = 0; _apuestas = 0;
            for (int t = 0; t < _n; t++) { _cCalle[t] = 0; _actuo[t] = false; }
            for (int k = 1; k <= _n; k++)
            {
                int t = (_boton + k) % _n;
                if (DebeActuar(t)) { _turno = t; return true; }
            }
            _calle = 4; // todos all-in: se reparte hasta el final
            return false;
        }

        private double FuerzaActual(int s)
        {
            if (_calleFuerza != _calle)
            {
                _calleFuerza = _calle;
                int nb = _calle == 0 ? 0 : _calle + 2;
                for (int t = 0; t < _n; t++)
                    if (_activo[t]) _fuerza[t] = _a.Fuerza(_cartas[2 * t], _cartas[2 * t + 1], _board, nb);
            }
            return _fuerza[s];
        }

        /// <summary>Acción muestreada del modelo para el jugador en turno (rivales siempre; yo fuera del árbol).</summary>
        private int AccionModelo()
        {
            int s = _turno;
            int toCall = _apuesta - _cCalle[s];
            double po = toCall == 0 ? 0 : toCall / (double)(_bote + toCall);
            if (s == _yo && _a.RolloutPropio)
            {
                // Equity aproximada contra el campo: fuerza vs 1 mano elevada al número de rivales.
                double eq = Math.Pow(FuerzaActual(s), _activos - 1);
                if (_apuestas < 4 && eq > Math.Min(0.75, 1.5 / _activos)) return 2;
                return toCall == 0 || eq >= po ? 1 : 0;
            }
            Politica(_a._modelo, FuerzaActual(s), _calle == 0, toCall > 0, po, _dVpip[s], _dAgr[s], out double pf, out double pc, out double pr);
            if (_apuestas >= 4) { pc += pr; pr = 0; }
            double u = _a._rng.NextDouble();
            return u < pf ? 0 : u < pf + pc ? 1 : 2;
        }

        /// <summary>Reparte el bote al final de la simulación (sin botes laterales: con 10 000 fichas casi nunca hay all-in).</summary>
        private void Repartir()
        {
            if (_activos == 1)
            {
                for (int s = 0; s < _n; s++) if (_activo[s]) _gana[s] = _bote;
                return;
            }
            int mejor = ResultadoShowdown(_activo, out int g, _valores);
            int parte = _bote / g;
            for (int s = 0; s < _n; s++) if (_activo[s] && _valores[s] == mejor) _gana[s] = parte;
        }

        /// <summary>Utilidad del resultado de la mano para mí.</summary>
        private double Recompensa()
        {
            int neto = _gana[_yo] - _pagado[_yo];         // fichas que gano/pierdo desde ahora
            if (_a.Version < 4) return neto / 400.0;

            // Contexto de torneo: P(clasificar) ≈ Φ((mi stack − corte) / σ), con corte = stack del Q-ésimo mejor rival.
            // σ crece con las manos que faltan; en la última mano la utilidad es casi un escalón.
            int k = 0;
            for (int s = 0; s < _n; s++) if (s != _yo) _otros[k++] = _stack0[s] - _pagado[s] + _gana[s];
            double p = PClasificar(_stack0[_yo] + neto, k);
            // Unidades "fichas equivalentes": ΔP dividido por la pendiente local de P respecto a mis fichas.
            // Lejos del final ≈ fichas (EV); cerca del corte o del final, cuenta el rango, no las fichas.
            return (p - _p0) / _pendiente / 400.0 + neto / 40000.0;
        }

        /// <summary>P(clasificar) ≈ Φ((mi stack − corte)/σ); corte = stack del Q-ésimo mejor rival; σ crece con las manos que faltan.</summary>
        private double PClasificar(int mio, int k)
        {
            Array.Sort(_otros, 0, k);
            int corte = _q <= k ? _otros[k - _q] : int.MinValue / 2;
            return Sig(1.702 * (mio - corte) / _sigma);
        }
        private double _p0, _pendiente, _sigma;

        /// <summary>Referencia de la utilidad: stacks al empezar la mano (cada uno recupera lo que puso).</summary>
        private void PrepararUtilidad()
        {
            _sigma = _a.FactorSigma * SigmaMano * Math.Sqrt(2.0 * _manosTrasEsta) + 5;
            int k = 0;
            for (int s = 0; s < _n; s++) if (s != _yo) _otros[k++] = _stack0[s] + _cMano0[s];
            _p0 = PClasificar(_stack0[_yo] + _cMano0[_yo], k);
            _pendiente = 1.702 / _sigma * Math.Max(0.03, _p0 * (1 - _p0)); // piso: si P≈0 o ≈1 sigue habiendo señal
        }
        private readonly int[] _otros = new int[10];

        public ActionType DecidirIsmcts(Stopwatch reloj)
        {
            var raiz = new Nodo();
            var camino = new List<(Nodo, int)>(16);
            PrepararUtilidad();
            // Rango inicial = el bote: garantiza exploración mínima aunque las primeras muestras sean malas.
            double rMin = -_o.Pot / 800.0, rMax = _o.Pot / 800.0; int it = 0;

            while (it < _a.MaxIteraciones && (_a._iteracionesFijas > 0 || (it & 15) != 0 || reloj.ElapsedMilliseconds < _a.PresupuestoMs))
            {
                Determinizar();
                Reiniciar();
                camino.Clear();
                Nodo nodo = raiz;
                // Exploración UCB proporcional al RANGO de recompensas visto (la desviación típica colapsa
                // cuando casi todo es FOLD = 0 y la búsqueda deja de probar las otras acciones).
                double c = _a.KExploracion * Math.Max(1e-6, rMax - rMin);

                bool sigue = true;
                while (sigue)
                {
                    int accion;
                    if (_turno == _yo && nodo != null)
                    {
                        accion = Seleccionar(nodo, c);
                        camino.Add((nodo, accion));
                        bool nuevo = nodo.N[accion] == 0;
                        nodo = nuevo ? null : (nodo.Hijo[accion] ??= new Nodo()); // expansión: un nodo por iteración
                    }
                    else
                    {
                        accion = AccionModelo();
                        if (nodo != null) nodo = nodo.Hijo[accion] ??= new Nodo();
                    }
                    sigue = Aplicar(accion);
                }
                Repartir();
                double r = Recompensa();
                foreach (var (nd, a) in camino) { nd.N[a]++; nd.W[a] += r; nd.Total++; }
                if (r < rMin) rMin = r; if (r > rMax) rMax = r;
                it++;
            }

            int best = 1;
            for (int a = 0; a < 3; a++)
            {
                if (raiz.N[a] == 0) continue;
                bool mejor = _a.ElegirPorMedia
                    ? raiz.N[a] * 10 >= it && raiz.W[a] / raiz.N[a] > raiz.W[best] / Math.Max(1, raiz.N[best])
                    : raiz.N[a] > raiz.N[best];
                if (mejor || raiz.N[best] == 0) best = a;
            }
            _a.UltimaRaiz = $"it={it} F:{raiz.N[0]}/{(raiz.N[0] > 0 ? raiz.W[0] / raiz.N[0] : 0):F3} C:{raiz.N[1]}/{(raiz.N[1] > 0 ? raiz.W[1] / raiz.N[1] : 0):F3} R:{raiz.N[2]}/{(raiz.N[2] > 0 ? raiz.W[2] / raiz.N[2] : 0):F3}";
            if (best == 0 && _o.ToCall == 0) best = 1;
            if (best == 2 && !_o.CanRaise) best = 1;
            return (ActionType)best;
        }

        /// <summary>UCB1 sobre las acciones legales del nodo (sin FOLD gratuito, sin RAISE tras el tope).</summary>
        private int Seleccionar(Nodo nodo, double c)
        {
            bool enfrenta = _cCalle[_turno] < _apuesta;
            bool puedeSubir = _apuestas < 4;
            int mejor = -1; double mejorV = double.NegativeInfinity;
            for (int a = 0; a < 3; a++)
            {
                if (a == 0 && !enfrenta) continue;
                if (a == 2 && !puedeSubir) continue;
                if (nodo.N[a] == 0) return a;
                double v = nodo.W[a] / nodo.N[a] + c * Math.Sqrt(Math.Log(nodo.Total) / nodo.N[a]);
                if (v > mejorV) { mejorV = v; mejor = a; }
            }
            return mejor;
        }
    }

    // ================================================================== datos entrenados offline (Laboratorio)
    // <TABLA169>
    // Equity de cada mano inicial contra 1 mano aleatoria (Monte Carlo, 60 000 simulaciones por mano).
    private static readonly double[] Preflop169 = {
        0.5045, 0.3226, 0.3301, 0.3431, 0.3396, 0.3452, 0.3686, 0.3897, 0.4158, 0.4450, 0.4727, 0.5033, 0.5498,
        0.3595, 0.5383, 0.3528, 0.3645, 0.3619, 0.3671, 0.3747, 0.4017, 0.4240, 0.4514, 0.4810, 0.5156, 0.5555,
        0.3694, 0.3880, 0.5680, 0.3814, 0.3819, 0.3820, 0.3970, 0.4065, 0.4355, 0.4604, 0.4913, 0.5215, 0.5659,
        0.3807, 0.3953, 0.4139, 0.6032, 0.4024, 0.4080, 0.4131, 0.4285, 0.4420, 0.4694, 0.4984, 0.5358, 0.5790,
        0.3762, 0.3946, 0.4153, 0.4332, 0.6335, 0.4213, 0.4297, 0.4474, 0.4609, 0.4770, 0.5137, 0.5403, 0.5777,
        0.3804, 0.4016, 0.4174, 0.4336, 0.4542, 0.6661, 0.4511, 0.4595, 0.4807, 0.4966, 0.5220, 0.5543, 0.5873,
        0.4039, 0.4092, 0.4276, 0.4451, 0.4621, 0.4771, 0.6903, 0.4778, 0.4955, 0.5154, 0.5388, 0.5598, 0.5964,
        0.4232, 0.4330, 0.4362, 0.4580, 0.4735, 0.4923, 0.5095, 0.7189, 0.5185, 0.5351, 0.5525, 0.5782, 0.6083,
        0.4496, 0.4540, 0.4653, 0.4747, 0.4869, 0.5047, 0.5208, 0.5362, 0.7489, 0.5554, 0.5724, 0.5941, 0.6300,
        0.4725, 0.4797, 0.4898, 0.5041, 0.5031, 0.5267, 0.5387, 0.5578, 0.5778, 0.7756, 0.5817, 0.6099, 0.6310,
        0.5030, 0.5064, 0.5194, 0.5309, 0.5346, 0.5417, 0.5587, 0.5755, 0.5997, 0.6024, 0.7982, 0.6145, 0.6422,
        0.5359, 0.5423, 0.5475, 0.5584, 0.5676, 0.5745, 0.5825, 0.5997, 0.6189, 0.6238, 0.6349, 0.8227, 0.6569,
        0.5734, 0.5837, 0.5949, 0.5978, 0.5975, 0.6106, 0.6214, 0.6269, 0.6463, 0.6537, 0.6612, 0.6740, 0.8522,
    };
    // </TABLA169>

    // <RED>
    // MLP 27-24-1 entrenado con 300,000 manos postflop (etiqueta: equity Monte Carlo vs 1 mano). MAE prueba 0.0312.
    private const int NOcultas = 24;
    private static readonly double[] W1 = { 0.372802, 0.144148, -0.319017, -0.119322, 0.261467, -0.390136, 0.590673, -0.220498, 0.646884, 1.126254, -0.062248, 0.647275, 0.323284, 0.696202, 0.623625, 0.069158, -0.223383, -0.048681, 0.496474, -0.239563, -0.48567, -0.108325, -0.106925, -0.227029, 0.288433, 0.108014, 0.347849, 0.244432, 0.240975, 0.397546, 0.558253, 0.484831, 0.281791, -0.040714, -0.435291, -1.432493, 1.119605, 0.306719, -0.95611, 0.680073, -0.895186, 0.302674, -0.446523, 0.007875, 0.332409, -0.056376, 0.410286, 0.05212, -0.983489, -1.844269, -0.014841, -0.090144, -0.839783, 0.004355, -0.400032, -0.095819, 0.172288, 0.139503, 0.151412, 0.268182, 0.577861, -1.058172, 1.271664, -1.301872, 0.335364, -0.109421, 0.81108, 1.046271, -0.196176, -0.208241, -0.037978, 0.09073, -0.097407, -0.621969, 0.135243, 0.259028, -0.381882, -0.347465, -0.012134, -0.86874, 0.133823, 0.428512, 0.029902, 0.56846, 0.310842, 0.332644, 0.325344, 0.360237, -0.829241, -0.585308, 0.275053, 0.252422, -0.409811, 0.230954, -0.085835, -0.012258, -0.053989, -0.025362, 0.114489, -0.120143, -2.154715, 0.030303, 0.015648, -0.082067, -0.081713, -0.033453, 0.016942, -0.021271, 0.351539, 0.350836, 0.201008, 0.236269, 0.126334, -0.289054, 0.84039, -1.13236, 0.356232, -1.350803, 1.029353, -1.523808, 0.382875, -1.131526, -0.032994, -0.70957, 0.04219, -0.356239, 0.647235, 0.561205, -0.249252, -0.204575, -4.64929, -0.041833, -0.198828, 0.642913, -0.035364, -0.313982, -0.331567, -0.264189, 0.172869, 0.115622, -0.540128, 0.50965, -1.492388, -0.292924, 1.215658, 0.417757, -0.203444, 0.192768, 0.040771, -0.293917, 0.851969, -0.0179, -0.018338, -0.00616, -0.127807, -0.05807, 0.021276, 1.753046, -0.09285, -0.002166, -0.338091, -0.29452, 0.293876, 0.522812, 0.467084, 0.133217, 0.215721, 0.225355, 0.152148, 0.314817, -0.968333, 1.172271, 0.261769, -0.394776, -0.436625, 0.068811, -0.369173, -0.103383, -0.008472, 0.325012, -0.006254, -1.598002, -0.729145, 0.287991, -0.455496, 0.513257, -0.025063, -0.175342, 0.139586, 0.550441, 0.422091, -0.810864, 0.528181, 0.329481, -0.096744, 0.059646, 0.157614, 0.353008, 0.138444, -0.313256, 0.096911, 0.038672, -1.691814, 0.172496, -0.943202, 0.012088, -0.344296, 0.737115, -0.284757, 0.210295, -0.183413, -1.099586, 0.102218, 0.293475, -0.368188, 0.216275, 0.367525, 0.070687, 0.00794, -0.204097, -0.021147, 0.78999, -1.978291, 0.516484, 0.829936, -0.519899, 0.920068, 0.859886, 0.120359, 0.091839, 0.788224, 0.533002, 0.178897, 0.503651, -0.977183, -0.582521, -0.502291, -0.206717, -1.20509, 0.365203, -0.016493, 0.465779, -0.054898, 0.140289, 0.108754, 0.062108, 0.359066, 0.175534, 0.355335, 0.539837, -1.234603, -1.33536, -1.444458, 0.355863, -1.129763, -0.217369, -1.061763, 0.012208, -0.148874, 0.017489, 0.121138, 0.512631, -0.361038, 0.209504, -0.81784, -0.206398, 0.269121, 0.115469, 0.531925, -0.506584, 0.573478, -0.092869, -0.453594, -0.206634, -0.595964, -0.912485, 0.751283, 0.385401, 0.610539, 0.991781, 0.503648, 1.13207, -0.486541, -0.102093, -0.172925, -0.205524, -0.016425, 1.097208, 0.60415, -0.13182, 0.691568, 0.820278, -0.005539, 0.11102, -0.016213, 0.277192, 0.057058, -0.149017, -0.669511, 0.262401, 0.054846, 0.642174, 0.166578, -0.235552, -0.055967, 0.298898, -0.010099, -0.246696, 0.023028, -0.509853, -0.482502, -0.346642, -0.373053, 0.169926, -0.751094, -0.940335, 0.339332, -0.195587, 0.208901, -0.379051, -0.097294, 0.10671, -0.308328, -0.23611, -0.877884, -0.56175, 0.776678, 0.267962, 0.113204, -0.104681, 0.077626, -1.053798, -1.279255, -1.071887, -0.023577, -1.3053, 0.127292, -1.005665, -0.032061, -0.746584, 0.004525, -0.885754, 0.124979, 0.08567, -0.356753, -0.096283, -1.438816, 0.072161, 0.044944, 0.714196, -0.086939, -0.141714, -0.023794, 0.189005, 0.310699, -0.791805, 0.025581, 0.10002, 0.926656, 0.38731, 0.57673, -0.827934, 0.252852, -1.391612, 0.782053, -0.11328, 0.503144, 0.004526, -0.119248, -0.597131, 0.482287, -0.213535, -0.360354, 1.170272, -0.03418, -0.171243, -0.221884, 0.218688, 0.145952, -0.403368, -0.464946, -0.294126, -0.764529, -0.031467, -0.1111, -0.374558, 0.126648, -1.665195, -1.636925, -0.12004, -0.133299, 0.096467, 0.049156, 0.443512, 0.064803, 0.116465, -0.290076, 1.479501, -0.251896, -0.085242, 0.949347, -0.233123, -0.086367, 0.559657, -0.118976, -0.628268, -0.634729, 0.522848, -0.435398, 0.122842, -0.395385, -0.206932, 0.042286, 0.072, -2.269125, -1.539442, -0.318327, -0.319479, -0.059941, 0.134895, 0.266583, 0.030802, 0.128151, 0.392141, 1.246245, -0.540984, -0.003993, 0.620877, 0.020941, 0.237052, -0.735435, 0.708591, 0.6894, -0.325695, 0.175611, -0.207857, -0.02313, 0.031409, 0.901186, 0.020482, 1.348664, 0.650414, 0.186254, 0.382243, 0.189823, 0.189969, 0.445306, -0.261085, -0.044955, 0.047416, -0.233761, -0.914375, -0.414074, -0.652275, -0.117969, 0.74163, 0.431926, 0.172065, 0.108255, 0.487599, -0.051025, -0.087992, -1.371154, 0.2338, -0.969254, 0.362994, -0.895867, -0.344146, 1.064308, -1.115527, -0.430024, 0.044491, 0.050095, 0.008372, 0.230466, 0.03445, 0.209093, -1.757604, 1.335413, -0.115147, 0.010137, 0.585166, -0.368695, -0.07446, -0.125435, -0.805509, -0.118102, -0.05815, -0.038271, -0.451959, 0.000274, -0.458432, 0.381964, -0.042712, 1.246674, -1.050283, 0.455729, 0.947123, 0.917905, 0.280189, -0.11801, -0.146306, -0.003551, 0.441987, 0.279716, -0.25741, -0.176831, -0.427329, -0.236485, 0.636468, 0.72072, -0.15698, -0.942584, 0.114447, 0.157116, 0.195402, -1.036465, -0.567308, -0.653527, 0.401344, 0.395384, 0.200161, -1.440858, -0.329747, 0.071753, 0.353438, 0.14739, -0.325979, -0.00721, -0.031422, 0.090174, -0.127799, 1.684214, 0.528254, 0.490668, -0.837451, -0.156622, -0.095793, -1.252255, 0.275393, 0.259167, 0.315755, 0.412589, -0.064195, 0.213308, 0.848109, 0.76367, -1.115165, -1.177557, 0.156942, 0.474941, -0.418085, 0.823789, -0.807389, 0.41743, 0.16059, -0.021127, -0.308013, -1.784285, -0.264553, -0.048863, -0.46703, 0.770773, -0.187361, 0.091157, -0.246772, -0.118046, -0.140322, -0.203719, 0.780052, -0.420311, -0.146767, -0.220367, 0.422617, 0.39222, 0.90604, 0.123584, 0.118573, 1.254955, 0.830284, -0.490759, 0.007086, -0.240565, -0.001587, 0.396133, -0.100028, -0.580534, 0.130582, 0.24108, -0.13618, 0.044262, -0.847044, 0.343473, -0.112158, -0.173449, -0.089668, -0.308178, -0.406874, -0.798334, 0.21111, 1.226474, -0.756917, -0.311541, 0.651008, -0.287234, -0.110151, 0.02183, -0.266551, 0.240586, 0.530021, -0.830668, -0.196716, -1.730644, -0.737984, 0.034866, -0.181307, 0.22157, 0.026439, 0.078655, 1.169224, -0.081285, 0.304684, 0.316215, 0.610885, 0.14883, 0.311579, -0.040108, 0.118603, -1.497684, 0.640062, -0.00178, -0.028655, -0.347171, -0.216867, -0.722312, 0.061705, -0.629169, -0.034021, 0.442929, 0.517879, 0.336642, -0.438691, -0.519771, -0.722915, -0.07238, 0.071458, -0.017017, -0.770195 };
    private static readonly double[] B1 = { -0.141044, 0.378255, 0.120531, 0.331637, 0.167212, -0.012058, 0.47851, 0.306926, 0.137097, 0.273944, 0.046455, -0.152452, 0.268076, 0.07957, -0.60093, -0.207712, 0.120278, -0.02495, 0.003929, -0.174532, 0.020075, 0.199666, -0.305883, 0.35872 };
    private static readonly double[] W2 = { 0.147808, -0.914621, 0.64869, -0.828735, -0.894443, 1.32714, -0.679698, 0.880312, 0.554143, -0.365241, 0.452733, 0.328001, -1.375542, -0.805108, -0.805894, -0.403276, 0.224881, -0.560522, 0.339784, -1.37475, 1.147384, 0.522834, -1.135006, -0.519832 };
    private const double B2 = 0.085919;
    // </RED>
}
