using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AgentsPoker.Core;
using AgentsPoker.Core.Agents;
using AgentsPoker.Sim;

/// <summary>
/// Mesas de entrenamiento y validacion para cualquier agente entrenable ("heroe"): 30 manos, stack 10 000, top 3 clasifica (o solo
/// el 1.o en mesa final). Una semilla fija asientos y cartas: distintos parametros juegan la misma mesa (comparacion pareada).
/// Reparto duplicado: las mesas van en bloques con el mismo mazo y los mismos rivales en el mismo orden circular; entre mesas del
/// bloque rota la mesa completa, de modo que el heroe juega las cartas de cada asiento.
/// </summary>
public sealed class Arena
{
    private const int ManosPorMesa = 30;
    private const string Boss = "Archimago";        // rival FIJO y CONGELADO, cargado como caja negra
    private const int SimsJackpot = 80;             // jackpot esta congelado: solo es rival
    public const int RotacionesEntreno = 3;         // rotaciones por mazo al entrenar; en validacion se rota por TODOS los asientos
    private const double ProbMesaCorta = 0.25;      // fraccion de mesas de entrenamiento con menos de 6 jugadores
    private const double ProbMesaMuyCorta = 0.30;   // ... de esas, fraccion de 2-3 jugadores (entrena el sub-regimen corto / heads-up)

    /// <summary>Rivales del heroe y si se juega con reglas de MESA FINAL (solo gana el 1.o).</summary>
    private sealed class Lineup
    {
        public readonly string[] Rivales;
        public readonly bool Final;
        public int Jugadores => Rivales.Length + 1;
        public Lineup(bool final, params string[] rivales) { Final = final; Rivales = rivales; }
    }

    // ENTRENAMIENTO: campeon de PokerDaemon, jackpot, integrados, autojuego (FI_base fijo; FI_camp cambia al promover) y Archimago.
    private static readonly Lineup[] Entreno =
    {
        new Lineup(false, "PokerDaemon_camp", "jackpot", "jackpot", "Heuristic", "Station"),
        new Lineup(false, "jackpot", "Heuristic", "Heuristic", "Raiser", "Random"),
        new Lineup(false, "PokerDaemon_camp", "jackpot", "Heuristic", "Station", "Raiser"),
        new Lineup(false, "Heuristic", "Heuristic", "Heuristic", "Station", "Raiser"),
        new Lineup(false, "FI_base", "FI_camp", "PokerDaemon_camp", "jackpot", "Heuristic"),
        new Lineup(false, "FI_base", "FI_base", "jackpot", "jackpot", "Raiser"),
        new Lineup(false, "PokerDaemon_camp", "PokerDaemon_camp", "jackpot", "Heuristic", "Random"),
        new Lineup(true, Boss, "PokerDaemon_camp", "jackpot", "Heuristic", "Station"),
        new Lineup(true, Boss, "FI_base", "FI_camp", "PokerDaemon_camp", "jackpot"),
    };

    // VALIDACION: MiAgente, Rival, jackpot_v0 y FI_degradado nunca aparecen al entrenar; los *_base son fijos.
    private static readonly Lineup[] Validacion =
    {
        new Lineup(false, "MiAgente", "Rival", "jackpot", "Heuristic", "Heuristic"),
        new Lineup(false, "jackpot_v0", "FI_degradado", "Heuristic", "Station", "Raiser"),
        new Lineup(false, "PokerDaemon_base", "jackpot", "jackpot", "Heuristic", "Station"),
        new Lineup(false, "Heuristic", "Heuristic", "Heuristic", "Heuristic", "Heuristic"),
        new Lineup(false, "FI_base", "FI_base", "PokerDaemon_base", "jackpot", "Heuristic"),
        new Lineup(true, Boss, "PokerDaemon_base", "jackpot", "Heuristic", "Heuristic"),
        new Lineup(true, Boss, "PokerDaemon_base", "jackpot"),
    };

    private readonly Lineup[] _entreno, _validacion;
    private readonly int _hilos;

    // Cada fabrica recibe una semilla derivada de la mesa: los agentes con azar propio (Random) juegan igual para todos los candidatos.
    private readonly Dictionary<string, Func<int, IPokerAgent>> _catalogo = new Dictionary<string, Func<int, IPokerAgent>>(StringComparer.Ordinal);

    /// <summary>Campeones actuales (rivales "FI_camp" y "PokerDaemon_camp"). Solo cambian al promover, entre generaciones.</summary>
    public double[] CampeonFI { get; set; }
    public double[] CampeonPD { get; set; }

    /// <summary>Mesas consecutivas que comparten mazo en cada lineup de validacion.</summary>
    public int[] BloquesValidacion => _validacion.Select(l => l.Jugadores).ToArray();

    /// <summary>archimago = null quita los lineups que lo incluyen (--sin-archimago).</summary>
    public Arena(string sdkDir, double[] baselineFI, double[] baselinePD, Func<IPokerAgent> archimago, int hilos)
    {
        _entreno = Entreno.Where(l => archimago != null || !l.Rivales.Contains(Boss)).ToArray();
        _validacion = Validacion.Where(l => archimago != null || !l.Rivales.Contains(Boss)).ToArray();
        _hilos = hilos > 0 ? hilos : Math.Max(1, Environment.ProcessorCount);

        var fi = AgenteEntrenable.Fi;
        var pd = AgenteEntrenable.Daemon;
        _catalogo["FI_base"] = _ => fi.Crear(baselineFI, fi.Sims);
        _catalogo["FI_camp"] = _ => fi.Crear(CampeonFI ?? baselineFI, fi.Sims);
        _catalogo["PokerDaemon_base"] = _ => pd.Crear(baselinePD, pd.Sims);
        _catalogo["PokerDaemon_camp"] = _ => pd.Crear(CampeonPD ?? baselinePD, pd.Sims);
        _catalogo["jackpot"] = _ => new jackpot(jackpot.ParametrosBase, SimsJackpot);
        if (archimago != null) _catalogo[Boss] = _ => archimago(); // instancia nueva por mesa, como en el torneo
        _catalogo["MiAgente"] = _ => new MiAgente();
        _catalogo["Rival"] = _ => new Rival();
        foreach (var kv in AgentLoader.Builtins) _catalogo[kv.Key] = _ => kv.Value();
        _catalogo["Random"] = s => new RandomAgent(s);

        // Versiones viejas: se compilan aparte con Roslyn (cada archivo es su propio ensamblado, sin choque de nombres).
        string rivales = Path.Combine(sdkDir, "Entrenamiento", "rivales");
        _catalogo["jackpot_v0"] = CompilarRival(Path.Combine(rivales, "jackpot_v0.cs"), SimsJackpot);
        _catalogo["FI_degradado"] = CompilarRival(Path.Combine(rivales, "FI_degradado.cs"), fi.Sims);
    }

    /// <summary>Fabrica de un agente por su constructor interno (double[] parametros = null -> los suyos, int sims fijas).</summary>
    private static Func<int, IPokerAgent> CompilarRival(string ruta, int sims)
    {
        var tipo = AgentLoader.AgentTypes(AgentLoader.LoadAssembly(ruta)).First();
        var ctor = tipo.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(double[]), typeof(int) }, null)
            ?? throw new InvalidOperationException($"{Path.GetFileName(ruta)} no tiene constructor (double[], int).");
        return _ => (IPokerAgent)ctor.Invoke(new object[] { null, sims });
    }

    /// <summary>
    /// Sienta la mesa de una semilla (orden circular de los rivales, asiento base del heroe y mazo). La rotacion gira la mesa
    /// completa: cada asiento recibe siempre las mismas cartas.
    /// </summary>
    private PokerTable SentarMesa(IPokerAgent heroe, string nombreHeroe, string[] rivales, int semilla, int rotacion)
    {
        var rng = new Random(semilla);
        var orden = new List<(string Nombre, IPokerAgent Agente)>();
        for (int i = 0; i < rivales.Length; i++) orden.Add(($"{rivales[i]}_{i + 1}", _catalogo[rivales[i]](unchecked(semilla * 31 + i))));
        for (int i = orden.Count - 1; i > 0; i--)
        {
            int k = rng.Next(i + 1);
            (orden[i], orden[k]) = (orden[k], orden[i]);
        }
        orden.Insert(0, (nombreHeroe, heroe));
        int n = orden.Count, primero = (rng.Next(n) + rotacion) % n;
        var mesa = new PokerTable(GameConfig.Training(seed: rng.Next()));
        for (int asiento = 0; asiento < n; asiento++)
        {
            var a = orden[(asiento - primero + n) % n];
            mesa.Seat(a.Agente, a.Nombre);
        }
        return mesa;
    }

    /// <summary>Juega una mesa completa y devuelve el resultado del heroe. sims = 0 usa su reloj real.</summary>
    private (bool Clasifica, int Rank, int Jugadores) Jugar(AgenteEntrenable ag, double[] theta, int sims, string[] rivales, int semilla, bool final, int rotacion)
    {
        var mesa = SentarMesa(ag.Crear(theta, sims), ag.Nombre, rivales, semilla, rotacion);
        int n = mesa.SeatCount;
        var partida = final
            ? new TableMatch(mesa, MatchInfo.Standalone(ManosPorMesa, MatchInfo.FinalTableQualifyingSpots, true, n))
            : new TableMatch(mesa, handsToPlay: ManosPorMesa, qualifiers: Math.Min(3, n - 1));
        partida.PlayAll();
        var st = partida.GetStandings().First(s => s.Name == ag.Nombre);
        return (st.Qualifies, st.Rank, n);
    }

    /// <summary>Puntaje de entrenamiento: clasificar es lo que importa; el puesto solo desempata.</summary>
    private double JugarEntreno(AgenteEntrenable ag, double[] theta, int semillaGeneracion, int m)
    {
        var (rivales, final, semilla, rotacion) = MesaDeGeneracion(semillaGeneracion, m);
        var r = Jugar(ag, theta, ag.Sims, rivales, semilla, final, rotacion);
        return (r.Clasifica ? 1.0 : 0.0) + 0.1 * (r.Jugadores - r.Rank) / (double)Math.Max(1, r.Jugadores - 1);
    }

    /// <summary>
    /// Mesa m de una generacion: bloques de RotacionesEntreno mesas con el mismo mazo y lineup, rotando al heroe en pasos
    /// equiespaciados. Si hay menos asientos que rotaciones, las sobrantes usan otro mazo (nunca se repite una mesa).
    /// </summary>
    private (string[] Rivales, bool Final, int Semilla, int Rotacion) MesaDeGeneracion(int semillaGeneracion, int m)
    {
        int bloque = m / RotacionesEntreno, paso = m % RotacionesEntreno;
        int semilla = unchecked(semillaGeneracion * 7919 + bloque * 104729);
        var (rivales, final) = ElegirLineup(semilla);
        int n = rivales.Length + 1;
        if (n >= RotacionesEntreno) return (rivales, final, semilla, paso * n / RotacionesEntreno);
        return (rivales, final, unchecked(semilla + paso / n * 15_485_863), paso % n);
    }

    /// <summary>Lineup al azar; a veces mesa corta (a Archimago nunca se le quita el asiento: la final real siempre lo incluye).</summary>
    private (string[] Rivales, bool Final) ElegirLineup(int semilla)
    {
        var rng = new Random(unchecked(semilla * 31 + 17));
        var lineup = _entreno[(int)(rng.NextDouble() * _entreno.Length)];
        var rivales = lineup.Rivales.ToList();
        if (rng.NextDouble() < ProbMesaCorta)
        {
            int quitar = rng.Next(1, 3);
            if (rng.NextDouble() < ProbMesaMuyCorta) quitar = Math.Min(quitar + 2, rivales.Count - 1);
            for (int q = 0; q < quitar; q++)
            {
                var quitables = Enumerable.Range(0, rivales.Count).Where(i => rivales[i] != Boss).ToList();
                if (quitables.Count > 0) rivales.RemoveAt(quitables[rng.Next(quitables.Count)]);
            }
        }
        return (rivales.ToArray(), lineup.Final);
    }

    /// <summary>Fitness de cada candidato: todos juegan las MISMAS mesas.</summary>
    public double[] EvaluarGeneracion(AgenteEntrenable ag, double[][] candidatos, int mesas, int semillaGeneracion, CancellationToken ct)
    {
        var puntos = new double[candidatos.Length * mesas];
        Parallel.For(0, puntos.Length, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = _hilos },
            idx => puntos[idx] = JugarEntreno(ag, candidatos[idx / mesas], semillaGeneracion, idx % mesas));
        return candidatos.Select((_, c) => puntos.Skip(c * mesas).Take(mesas).Sum() / mesas).ToArray();
    }

    /// <summary>Acumulador de validacion: [vector][lineup] -> clasifico o no en cada mesa.</summary>
    public List<bool>[][] NuevoAcumulador(int vectores) =>
        Enumerable.Range(0, vectores).Select(_ => _validacion.Select(l => new List<bool>()).ToArray()).ToArray();

    /// <summary>
    /// Juega las mesas de validacion [desde, hasta) de cada lineup para varios vectores con las mismas semillas y agrega el
    /// resultado a acc. sims = 0 usa el reloj real del agente (como en el torneo).
    /// </summary>
    public void JugarValidacion(AgenteEntrenable ag, double[][] vectores, int sims, int semillaBase, int desde, int hasta, List<bool>[][] acc, CancellationToken ct)
    {
        int L = _validacion.Length, porLineup = hasta - desde;
        var res = new bool[vectores.Length * L * porLineup];
        // Con reloj real el heroe necesita CPU propia por decision: se deja un nucleo libre.
        int hilos = sims == 0 ? Math.Max(1, _hilos - 1) : _hilos;
        Parallel.For(0, res.Length, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = hilos }, idx =>
        {
            int v = idx / (L * porLineup), l = idx / porLineup % L, m = desde + idx % porLineup;
            var lineup = _validacion[l];
            int semilla = unchecked(semillaBase + l * 1_000_003 + m / lineup.Jugadores * 7_919);
            res[idx] = Jugar(ag, vectores[v], sims, lineup.Rivales, semilla, lineup.Final, m % lineup.Jugadores).Clasifica;
        });
        for (int i = 0; i < res.Length; i++) acc[i / (L * porLineup)][i / porLineup % L].Add(res[i]);
    }

    /// <summary>Mesas de entrenamiento por segundo en esta maquina (calibra el tamano de las generaciones).</summary>
    public double MedirThroughput(AgenteEntrenable ag, double[] theta, int mesas)
    {
        var sw = Stopwatch.StartNew();
        Parallel.For(0, mesas, new ParallelOptions { MaxDegreeOfParallelism = _hilos }, m => JugarEntreno(ag, theta, 1, m));
        return mesas / Math.Max(0.001, sw.Elapsed.TotalSeconds);
    }
}
