using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AgentsPoker.Core;
using AgentsPoker.Core.Agents;
using AgentsPoker.Sim;

/// <summary>
/// Mesas de entrenamiento y validacion para FI. Todas las mesas son de 30 manos, stack 10 000 y top 3 clasifica.
/// Una "semilla" fija los asientos y las cartas, asi distintos parametros de FI juegan exactamente la misma mesa
/// (numeros aleatorios comunes: la comparacion entre candidatos es pareada y mucho menos ruidosa).
/// </summary>
public sealed class Arena
{
    public const int SimsFI = 180;
    public const int SimsJackpot = 80;
    public const int ManosPorMesa = 30;

    // Rivales de ENTRENAMIENTO: jackpot (el rival real del torneo, congelado) + agentes integrados + autojuego.
    // Autojuego: "FI_base" es SIEMPRE el FI original (nunca cambia) y "FI_camp" es el campeon actual, que solo cambia cuando
    // una promocion supera la validacion. Asi FI practica contra agentes mas fuertes que los integrados sin perseguir un
    // blanco movil como en el entrenamiento anterior (copias de si mismo + Hall of Fame sin validar).
    public static readonly (string Nombre, string[] Rivales)[] LineupsEntreno =
    {
        ("JP2+Heur2+Station", new[] { "jackpot", "jackpot", "Heuristic", "Heuristic", "Station" }),
        ("JP+Heur2+Raiser+Random", new[] { "jackpot", "Heuristic", "Heuristic", "Raiser", "Random" }),
        ("JP3+Heur+Station", new[] { "jackpot", "jackpot", "jackpot", "Heuristic", "Station" }),
        ("Heur3+Station+Raiser", new[] { "Heuristic", "Heuristic", "Heuristic", "Station", "Raiser" }),
        ("FIbase+FIcamp+JP+Heur+Station", new[] { "FI_base", "FI_camp", "jackpot", "Heuristic", "Station" }),
        ("FIbase2+JP2+Raiser", new[] { "FI_base", "FI_base", "jackpot", "jackpot", "Raiser" }),
    };

    // Rivales de VALIDACION: los dos primeros lineups tienen agentes que FI nunca ve al entrenar.
    public static readonly (string Nombre, string[] Rivales)[] LineupsValidacion =
    {
        ("Repo (MiAgente+Rival+JP+Heur2)", new[] { "MiAgente", "Rival", "jackpot", "Heuristic", "Heuristic" }),
        ("Ajenos (JPviejo+FIdegradado+Heur+Station+Raiser)", new[] { "jackpot_v0", "FI_degradado", "Heuristic", "Station", "Raiser" }),
        ("Rival real (JP2+Heur2+Station)", new[] { "jackpot", "jackpot", "Heuristic", "Heuristic", "Station" }),
        ("Integrados (Heur5)", new[] { "Heuristic", "Heuristic", "Heuristic", "Heuristic", "Heuristic" }),
        ("Espejo (FIbase2+JP+Heur+Station)", new[] { "FI_base", "FI_base", "jackpot", "Heuristic", "Station" }),
    };

    // Cada fabrica recibe una semilla derivada de la mesa: los agentes con azar propio (Random) juegan igual para todos los candidatos.
    private readonly Dictionary<string, Func<int, IPokerAgent>> _catalogo = new Dictionary<string, Func<int, IPokerAgent>>(StringComparer.Ordinal);
    private readonly int _hilos = Math.Max(1, Environment.ProcessorCount);

    /// <summary>Campeon actual (lo usa el rival "FI_camp"). Cambia solo al promover; se fija dentro de una generacion.</summary>
    public double[] Campeon { get; set; }

    public Arena(string dirRivales, string dirAgents, double[] baseline)
    {
        _catalogo["FI_base"] = _ => new FI((double[])baseline.Clone(), SimsFI);
        _catalogo["FI_camp"] = _ => new FI((double[])(Campeon ?? baseline).Clone(), SimsFI);
        _catalogo["jackpot"] = _ => new jackpot(jackpot.ParametrosBase, SimsJackpot);
        _catalogo["MiAgente"] = _ => new MiAgente();
        _catalogo["Rival"] = _ => new Rival();
        foreach (var kv in AgentLoader.Builtins)
        {
            var fabrica = kv.Value;
            _catalogo[kv.Key] = kv.Key.Equals("Random", StringComparison.OrdinalIgnoreCase) ? (Func<int, IPokerAgent>)(s => new RandomAgent(s)) : (_ => fabrica());
        }

        // Versiones viejas: se compilan aparte con Roslyn (cada archivo es su propio ensamblado, sin choque de nombres).
        var jpViejo = AgentLoader.Resolve(Path.Combine(dirRivales, "jackpot_v0.cs"), dirAgents, SimsJackpot).Create;
        _catalogo["jackpot_v0"] = _ => jpViejo();
        var fiViejo = AgentLoader.Resolve(Path.Combine(dirRivales, "FI_degradado.cs"), dirAgents, SimsFI).Create;
        _catalogo["FI_degradado"] = _ => fiViejo();
    }

    public readonly struct Resultado
    {
        public readonly bool Clasifica;
        public readonly int Rank;
        public readonly int Jugadores;
        public Resultado(bool clasifica, int rank, int jugadores) { Clasifica = clasifica; Rank = rank; Jugadores = jugadores; }

        /// <summary>Puntaje de entrenamiento: clasificar es lo que importa; el puesto solo desempata.</summary>
        public double Puntaje => (Clasifica ? 1.0 : 0.0) + 0.1 * (Jugadores - Rank) / (double)Math.Max(1, Jugadores - 1);
    }

    /// <summary>Juega una mesa completa. simsFI = 0 usa el reloj real de FI (como en el torneo).</summary>
    public Resultado Jugar(double[] theta, int simsFI, string[] rivales, int semilla)
    {
        var rng = new Random(semilla);
        var asientos = new List<(string Nombre, IPokerAgent Agente)> { ("FI", new FI(theta, simsFI)) };
        for (int i = 0; i < rivales.Length; i++) asientos.Add(($"{rivales[i]}_{i + 1}", _catalogo[rivales[i]](unchecked(semilla * 31 + i))));
        for (int i = asientos.Count - 1; i > 0; i--)
        {
            int k = rng.Next(i + 1);
            (asientos[i], asientos[k]) = (asientos[k], asientos[i]);
        }

        var mesa = new PokerTable(GameConfig.Training(seed: rng.Next()));
        foreach (var a in asientos) mesa.Seat(a.Agente, a.Nombre);
        int n = asientos.Count;
        var partida = new TableMatch(mesa, handsToPlay: ManosPorMesa, qualifiers: Math.Min(3, n - 1));
        partida.PlayAll();
        var st = partida.GetStandings().First(s => s.Name == "FI");
        return new Resultado(st.Qualifies, st.Rank, n);
    }

    /// <summary>Mesa de entrenamiento i de una generacion: lineup al azar y, a veces, mesa de 4-5 jugadores.</summary>
    public static string[] MesaEntreno(int semilla)
    {
        var rng = new Random(unchecked(semilla * 31 + 17));
        var rivales = LineupsEntreno[rng.Next(LineupsEntreno.Length)].Rivales.ToList();
        if (rng.NextDouble() < 0.25)
        {
            int quitar = rng.Next(1, 3);
            for (int q = 0; q < quitar; q++) rivales.RemoveAt(rng.Next(rivales.Count));
        }
        return rivales.ToArray();
    }

    /// <summary>Fitness de cada candidato: todos juegan las MISMAS mesas (semillas compartidas).</summary>
    public double[] EvaluarGeneracion(double[][] candidatos, int mesas, int semillaGeneracion, CancellationToken ct)
    {
        int lambda = candidatos.Length;
        var suma = new double[lambda * mesas];
        Parallel.For(0, lambda * mesas, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = _hilos }, idx =>
        {
            int c = idx / mesas, m = idx % mesas;
            int semilla = unchecked(semillaGeneracion * 7919 + m * 104729);
            suma[idx] = Jugar(candidatos[c], SimsFI, MesaEntreno(semilla), semilla).Puntaje;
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
    /// Juega mesas de validacion [desde, hasta) por lineup para varios agentes con las mismas semillas.
    /// clasif[agente][lineup] acumula 1/0 por mesa.
    /// </summary>
    public void JugarValidacion(double[][] agentes, int simsFI, int semillaBase, int desde, int hasta, List<byte>[][] clasif, CancellationToken ct)
    {
        int L = LineupsValidacion.Length, A = agentes.Length, porLineup = hasta - desde;
        var res = new byte[A * L * porLineup];
        // Con reloj real (simsFI = 0) FI necesita CPU propia por decision: se deja un nucleo libre y nunca mas hilos que nucleos.
        int hilos = simsFI == 0 ? Math.Max(1, _hilos - 1) : _hilos;
        Parallel.For(0, res.Length, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = hilos }, idx =>
        {
            int a = idx / (L * porLineup), resto = idx % (L * porLineup);
            int l = resto / porLineup, m = desde + resto % porLineup;
            int semilla = unchecked(semillaBase + l * 1_000_003 + m * 7_919);
            res[idx] = Jugar(agentes[a], simsFI, LineupsValidacion[l].Rivales, semilla).Clasifica ? (byte)1 : (byte)0;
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

    /// <summary>Mesas por segundo con el baseline (para calibrar el tamano de las generaciones).</summary>
    public double MedirThroughput(double[] theta, int mesas)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Parallel.For(0, mesas, new ParallelOptions { MaxDegreeOfParallelism = _hilos }, m => Jugar(theta, SimsFI, MesaEntreno(m + 1), m + 1));
        return mesas / Math.Max(0.001, sw.Elapsed.TotalSeconds);
    }
}
