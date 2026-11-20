using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AgentsPoker.Core;
using AgentsPoker.Core.Agents;
using AgentsPoker.Sim;

/// <summary>
/// Mesas de entrenamiento y validacion para cualquier agente entrenable (FI o PokerDaemon como "heroe").
/// Todas las mesas son de 30 manos, stack 10 000 y top 3 clasifica. Una "semilla" fija los asientos y las cartas, asi
/// distintos parametros del heroe juegan exactamente la misma mesa (numeros aleatorios comunes: comparacion pareada).
/// </summary>
public sealed class Arena
{
    public const int ManosPorMesa = 30;

    /// <summary>Jefe Final real del torneo: rival FIJO y CONGELADO, cargado como caja negra (ver CargadorArchimago).</summary>
    public const string Boss = "Archimago";

    /// <summary>Una mesa tipo: rivales del heroe, si se juega con reglas de MESA FINAL (solo gana el 1.o) y su peso de muestreo.</summary>
    public sealed class Lineup
    {
        public readonly string Nombre;
        public readonly string[] Rivales;
        public readonly bool Final;
        public readonly double Peso;
        public Lineup(string nombre, string[] rivales, bool final = false, double peso = 1.0) { Nombre = nombre; Rivales = rivales; Final = final; Peso = peso; }
        public bool UsaArchimago => Array.IndexOf(Rivales, Boss) >= 0;
    }

    // Rivales de ENTRENAMIENTO (heterogeneos): PokerDaemon (campeon validado), jackpot (congelado), integrados y autojuego
    // controlado (FI_base = FI original fijo, FI_camp = campeon validado, que solo cambia al promover). 25% de mesas de 4-5.
    // Las 2 mesas finales con Archimago pesan 1 cada una (2 de 9 = 22% de las mesas): Archimago cuesta poco por mesa (ver
    // --probar-archimago) pero la mesa final solo premia al 1.o (tasa base 1/6), asi que su fitness es mas ruidoso y no conviene darle mas peso.
    private static readonly Lineup[] EntrenoTodos =
    {
        new Lineup("PDcamp+JP2+Heur+Station", new[] { "PokerDaemon_camp", "jackpot", "jackpot", "Heuristic", "Station" }),
        new Lineup("JP+Heur2+Raiser+Random", new[] { "jackpot", "Heuristic", "Heuristic", "Raiser", "Random" }),
        new Lineup("PDcamp+JP+Heur+Station+Raiser", new[] { "PokerDaemon_camp", "jackpot", "Heuristic", "Station", "Raiser" }),
        new Lineup("Heur3+Station+Raiser", new[] { "Heuristic", "Heuristic", "Heuristic", "Station", "Raiser" }),
        new Lineup("FIbase+FIcamp+PDcamp+JP+Heur", new[] { "FI_base", "FI_camp", "PokerDaemon_camp", "jackpot", "Heuristic" }),
        new Lineup("FIbase2+JP2+Raiser", new[] { "FI_base", "FI_base", "jackpot", "jackpot", "Raiser" }),
        new Lineup("PDcamp2+JP+Heur+Random", new[] { "PokerDaemon_camp", "PokerDaemon_camp", "jackpot", "Heuristic", "Random" }),
        new Lineup("MesaFinal_Real (Archimago+PDcamp+JP+Heur+Station)", new[] { Boss, "PokerDaemon_camp", "jackpot", "Heuristic", "Station" }, final: true),
        new Lineup("MesaFinal_Dura (Archimago+FIbase+FIcamp+PDcamp+JP)", new[] { Boss, "FI_base", "FI_camp", "PokerDaemon_camp", "jackpot" }, final: true),
    };

    // Rivales de VALIDACION: MiAgente, Rival, jackpot_v0 y FI_degradado nunca aparecen al entrenar; PokerDaemon_base es fijo.
    // La mesa final con Archimago es OBLIGATORIA (tambien en la certificacion).
    private static readonly Lineup[] ValidacionTodos =
    {
        new Lineup("Repo (MiAgente+Rival+JP+Heur2)", new[] { "MiAgente", "Rival", "jackpot", "Heuristic", "Heuristic" }),
        new Lineup("Ajenos (JPviejo+FIdegradado+Heur+Station+Raiser)", new[] { "jackpot_v0", "FI_degradado", "Heuristic", "Station", "Raiser" }),
        new Lineup("Rivales reales (PDbase+JP2+Heur+Station)", new[] { "PokerDaemon_base", "jackpot", "jackpot", "Heuristic", "Station" }),
        new Lineup("Integrados (Heur5)", new[] { "Heuristic", "Heuristic", "Heuristic", "Heuristic", "Heuristic" }),
        new Lineup("Espejo (FIbase2+PDbase+JP+Heur)", new[] { "FI_base", "FI_base", "PokerDaemon_base", "jackpot", "Heuristic" }),
        new Lineup("MesaFinal_Boss (Archimago+PDbase+JP+Heur2)", new[] { Boss, "PokerDaemon_base", "jackpot", "Heuristic", "Heuristic" }, final: true),
    };

    /// <summary>Lineups activos. Con --sin-archimago (degradacion EXPLICITA) se descartan los que lo incluyen.</summary>
    public static Lineup[] LineupsEntreno { get; private set; } = EntrenoTodos;
    public static Lineup[] LineupsValidacion { get; private set; } = ValidacionTodos;
    public static bool ConArchimago { get; private set; } = true;
    private static double _pesoEntreno = EntrenoTodos.Sum(l => l.Peso);

    /// <summary>Debe llamarse una vez, al inicio del proceso, antes de crear la Arena.</summary>
    public static void Configurar(bool conArchimago)
    {
        ConArchimago = conArchimago;
        LineupsEntreno = conArchimago ? EntrenoTodos : EntrenoTodos.Where(l => !l.UsaArchimago).ToArray();
        LineupsValidacion = conArchimago ? ValidacionTodos : ValidacionTodos.Where(l => !l.UsaArchimago).ToArray();
        _pesoEntreno = LineupsEntreno.Sum(l => l.Peso);
    }

    public static IReadOnlyList<string> NombresValidacion => LineupsValidacion.Select(l => l.Nombre).ToList();

    /// <summary>Fraccion de las mesas de entrenamiento (antes del recorte a 4-5 jugadores) que incluyen a Archimago.</summary>
    public static double ShareArchimagoEntreno => LineupsEntreno.Where(l => l.UsaArchimago).Sum(l => l.Peso) / _pesoEntreno;

    // Cada fabrica recibe una semilla derivada de la mesa: los agentes con azar propio (Random) juegan igual para todos los candidatos.
    private readonly Dictionary<string, Func<int, IPokerAgent>> _catalogo = new Dictionary<string, Func<int, IPokerAgent>>(StringComparer.Ordinal);
    private readonly int _hilos;

    /// <summary>Campeones actuales (rivales "FI_camp" y "PokerDaemon_camp"). Solo cambian al promover, entre generaciones.</summary>
    public double[] CampeonFI { get; set; }
    public double[] CampeonPD { get; set; }

    public Arena(string dirRivales, string dirAgents, double[] baselineFI, double[] baselinePD, InfoArchimago archimago, int hilos = 0)
    {
        if (ConArchimago && archimago == null)
            throw new ArchimagoNoDisponibleException("La Arena incluye a Archimago pero no se cargo (usa --sin-archimago solo para degradar de forma explicita).");
        _hilos = hilos > 0 ? hilos : Math.Max(1, Environment.ProcessorCount);
        var fi = CatalogoAgentes.FI_;
        var pd = CatalogoAgentes.PokerDaemon_;
        _catalogo["FI_base"] = _ => fi.Crear(baselineFI, CatalogoAgentes.SimsFI);
        _catalogo["FI_camp"] = _ => fi.Crear(CampeonFI ?? baselineFI, CatalogoAgentes.SimsFI);
        _catalogo["PokerDaemon_base"] = _ => pd.Crear(baselinePD, CatalogoAgentes.IteracionesPokerDaemon);
        _catalogo["PokerDaemon_camp"] = _ => pd.Crear(CampeonPD ?? baselinePD, CatalogoAgentes.IteracionesPokerDaemon);
        _catalogo["jackpot"] = _ => new jackpot(jackpot.ParametrosBase, CatalogoAgentes.SimsJackpot); // congelado
        if (archimago != null) _catalogo[Boss] = _ => archimago.Crear(); // instancia nueva por mesa, como en el torneo
        _catalogo["MiAgente"] = _ => new MiAgente();
        _catalogo["Rival"] = _ => new Rival();
        foreach (var kv in AgentLoader.Builtins)
        {
            var fabrica = kv.Value;
            _catalogo[kv.Key] = kv.Key.Equals("Random", StringComparison.OrdinalIgnoreCase) ? (Func<int, IPokerAgent>)(s => new RandomAgent(s)) : (_ => fabrica());
        }

        // Versiones viejas: se compilan aparte con Roslyn (cada archivo es su propio ensamblado, sin choque de nombres).
        var jpViejo = CrearConSims(Path.Combine(dirRivales, "jackpot_v0.cs"), dirAgents, CatalogoAgentes.SimsJackpot);
        _catalogo["jackpot_v0"] = _ => jpViejo();
        var fiViejo = CrearConSims(Path.Combine(dirRivales, "FI_degradado.cs"), dirAgents, CatalogoAgentes.SimsFI);
        _catalogo["FI_degradado"] = _ => fiViejo();

        foreach (var l in LineupsEntreno.Concat(LineupsValidacion))
            foreach (var r in l.Rivales)
                if (!_catalogo.ContainsKey(r)) throw new InvalidOperationException($"Lineup '{l.Nombre}' usa un rival desconocido: {r}");
    }

    /// <summary>
    /// Fabrica de un agente compilado aparte (Roslyn) con presupuesto FIJO de simulaciones: usa su constructor interno
    /// (double[] parametros, int sims) si existe (parametros = null -> sus ParametrosBase); si no, el publico sin argumentos.
    /// (AgentLoader v0.4.0 ya no recibe sims, asi que se resuelve aqui por reflexion.)
    /// </summary>
    private static Func<IPokerAgent> CrearConSims(string ruta, string dirAgents, int sims)
    {
        var spec = AgentLoader.Resolve(ruta, dirAgents);
        var tipo = AgentLoader.AgentTypes(AgentLoader.LoadAssembly(ruta)).First();
        var ctor = tipo.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                                       new[] { typeof(double[]), typeof(int) }, null);
        if (ctor == null) return spec.Create;
        return () => (IPokerAgent)ctor.Invoke(new object[] { null, sims });
    }

    public readonly struct Resultado
    {
        public readonly bool Clasifica;
        public readonly int Rank;
        public readonly int Jugadores;
        public Resultado(bool clasifica, int rank, int jugadores) { Clasifica = clasifica; Rank = rank; Jugadores = jugadores; }

        public bool Gana => Rank == 1;
        public bool Top3 => Rank <= 3;

        /// <summary>Bits por mesa de validacion: 1 = clasifica (regla de la mesa), 2 = gana (1.o), 4 = top 3.</summary>
        public byte Codigo => (byte)((Clasifica ? 1 : 0) | (Gana ? 2 : 0) | (Top3 ? 4 : 0));

        /// <summary>Puntaje de entrenamiento: clasificar es lo que importa; el puesto solo desempata.</summary>
        public double Puntaje => (Clasifica ? 1.0 : 0.0) + 0.1 * (Jugadores - Rank) / (double)Math.Max(1, Jugadores - 1);
    }

    /// <summary>Juega una mesa completa con el heroe ya creado contra los rivales indicados.</summary>
    public Resultado Jugar(IPokerAgent heroe, string nombreHeroe, string[] rivales, int semilla, bool mesaFinal = false)
    {
        var rng = new Random(semilla);
        var asientos = new List<(string Nombre, IPokerAgent Agente)> { (nombreHeroe, heroe) };
        for (int i = 0; i < rivales.Length; i++) asientos.Add(($"{rivales[i]}_{i + 1}", _catalogo[rivales[i]](unchecked(semilla * 31 + i))));
        for (int i = asientos.Count - 1; i > 0; i--)
        {
            int k = rng.Next(i + 1);
            (asientos[i], asientos[k]) = (asientos[k], asientos[i]);
        }

        var mesa = new PokerTable(GameConfig.Training(seed: rng.Next()));
        foreach (var a in asientos) mesa.Seat(a.Agente, a.Nombre);
        int n = asientos.Count;
        // Mesa final del torneo: los agentes ven o.Match.IsFinalTable = true y solo clasifica el 1.o.
        var partida = mesaFinal
            ? new TableMatch(mesa, MatchInfo.Standalone(ManosPorMesa, MatchInfo.FinalTableQualifyingSpots, true, n))
            : new TableMatch(mesa, handsToPlay: ManosPorMesa, qualifiers: Math.Min(3, n - 1));
        partida.PlayAll();
        var st = partida.GetStandings().First(s => s.Name == nombreHeroe);
        return new Resultado(st.Qualifies, st.Rank, n);
    }

    /// <summary>
    /// Mesa de entrenamiento de una generacion: lineup elegido por peso y, el 25% de las veces, mesa de 4-5 jugadores
    /// (a Archimago nunca se le quita el asiento: la mesa final real siempre lo incluye).
    /// </summary>
    public static (string[] Rivales, bool Final) MesaEntreno(int semilla)
    {
        var rng = new Random(unchecked(semilla * 31 + 17));
        double u = rng.NextDouble() * _pesoEntreno, acum = 0;
        var lineup = LineupsEntreno[LineupsEntreno.Length - 1];
        foreach (var l in LineupsEntreno)
        {
            acum += l.Peso;
            if (u < acum) { lineup = l; break; }
        }
        var rivales = lineup.Rivales.ToList();
        if (rng.NextDouble() < 0.25)
        {
            int quitar = rng.Next(1, 3);
            for (int q = 0; q < quitar; q++)
            {
                var quitables = Enumerable.Range(0, rivales.Count).Where(i => rivales[i] != Boss).ToList();
                if (quitables.Count > 0) rivales.RemoveAt(quitables[rng.Next(quitables.Count)]);
            }
        }
        return (rivales.ToArray(), lineup.Final);
    }

    /// <summary>Fitness de cada candidato: todos juegan las MISMAS mesas (semillas compartidas).</summary>
    public double[] EvaluarGeneracion(AgenteEntrenable ag, double[][] candidatos, int mesas, int semillaGeneracion, CancellationToken ct)
    {
        int lambda = candidatos.Length;
        var suma = new double[lambda * mesas];
        Parallel.For(0, lambda * mesas, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = _hilos }, idx =>
        {
            int c = idx / mesas, m = idx % mesas;
            int semilla = unchecked(semillaGeneracion * 7919 + m * 104729);
            var mesa = MesaEntreno(semilla);
            suma[idx] = Jugar(ag.Crear(candidatos[c], ag.SimsEntreno), ag.Nombre, mesa.Rivales, semilla, mesa.Final).Puntaje;
        });
        var fitness = new double[lambda];
        for (int c = 0; c < lambda; c++)
        {
            double s = 0;
            for (int m = 0; m < mesas; m++) s += suma[c * mesas + m];
            fitness[c] = s / mesas;
        }
        return fitness;
    }

    /// <summary>
    /// Juega mesas de validacion [desde, hasta) por lineup para varios vectores del mismo agente con las mismas semillas.
    /// sims = 0 usa el reloj real del agente (como en el torneo). clasif[vector][lineup] acumula, por mesa, el codigo
    /// Resultado.Codigo (bit 1 = clasifica con la regla de la mesa, 2 = gana, 4 = top 3).
    /// </summary>
    public void JugarValidacion(AgenteEntrenable ag, double[][] vectores, int sims, int semillaBase, int desde, int hasta, List<byte>[][] clasif, CancellationToken ct)
    {
        int L = LineupsValidacion.Length, A = vectores.Length, porLineup = hasta - desde;
        if (porLineup <= 0) return;
        var res = new byte[A * L * porLineup];
        // Con reloj real el heroe necesita CPU propia por decision: se deja un nucleo libre y nunca mas hilos que nucleos.
        int hilos = sims == 0 ? Math.Max(1, _hilos - 1) : _hilos;
        Parallel.For(0, res.Length, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = hilos }, idx =>
        {
            int a = idx / (L * porLineup), resto = idx % (L * porLineup);
            int l = resto / porLineup, m = desde + resto % porLineup;
            int semilla = unchecked(semillaBase + l * 1_000_003 + m * 7_919);
            var lineup = LineupsValidacion[l];
            res[idx] = Jugar(ag.Crear(vectores[a], sims), ag.Nombre, lineup.Rivales, semilla, lineup.Final).Codigo;
        });
        for (int a = 0; a < A; a++)
            for (int l = 0; l < L; l++)
                for (int m = 0; m < porLineup; m++)
                    clasif[a][l].Add(res[a * L * porLineup + l * porLineup + m]);
    }

    public static List<byte>[][] NuevoAcumulador(int agentes)
    {
        var acc = new List<byte>[agentes][];
        for (int a = 0; a < agentes; a++)
        {
            acc[a] = new List<byte>[LineupsValidacion.Length];
            for (int l = 0; l < LineupsValidacion.Length; l++) acc[a][l] = new List<byte>();
        }
        return acc;
    }

    /// <summary>Mesas de entrenamiento por segundo con el baseline del agente (para calibrar el tamano de las generaciones).</summary>
    public double MedirThroughput(AgenteEntrenable ag, double[] theta, int mesas)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Parallel.For(0, mesas, new ParallelOptions { MaxDegreeOfParallelism = _hilos },
            m => { var mesa = MesaEntreno(m + 1); Jugar(ag.Crear(theta, ag.SimsEntreno), ag.Nombre, mesa.Rivales, m + 1, mesa.Final); });
        return mesas / Math.Max(0.001, sw.Elapsed.TotalSeconds);
    }
}
