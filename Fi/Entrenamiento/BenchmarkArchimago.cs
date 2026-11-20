using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using AgentsPoker.Core;
using AgentsPoker.Core.Agents;

/// <summary>
/// --probar-archimago: carga a Archimago como caja negra, juega mesas finales y mide (a) excepciones/timeouts del motor,
/// (b) latencia por decision de cada agente con reloj real y (c) throughput de entrenamiento con y sin Archimago.
/// </summary>
public static class BenchmarkArchimago
{
    private const int Manos = 30;

    public static int Ejecutar(string sdkDir, OpcionesEntrenamiento op)
    {
        Console.WriteLine("=== Archimago: carga como caja negra y benchmark ===");
        InfoArchimago info;
        try { info = CargadorArchimago.Cargar(sdkDir, op.DirManaged); }
        catch (ArchimagoNoDisponibleException ex)
        {
            Console.WriteLine("NO SE PUDO CARGAR ARCHIMAGO:\n" + ex.Message);
            return 1;
        }
        Console.WriteLine($"  DLL: {info.RutaDll}  (origen: {info.Origen})");
        Console.WriteLine($"  Tipo: {info.Tipo.FullName} | IHandObserver: {(info.ImplementaObserver ? "SI" : "no")} | AgentsPoker.Core del laboratorio: v{info.VersionCoreCargada}");
        Console.WriteLine($"  Constructores: {info.Constructores}");
        Console.WriteLine($"  AgentsPoker.Core junto al juego: {info.CoreDelJuego ?? "(no esta en esa carpeta)"}");
        Console.WriteLine("  API publica (solo metadatos, sin tocar su logica): " + Superficie(info));

        Console.WriteLine("  Constantes de su configuracion (API publica): " + Constantes(info));
        if (op.ApiArchimago) { ListarApi(info); return 0; }

        int mesas = Math.Max(1, op.MesasBenchmark);
        string[] nombres = { "FI", "Archimago", "PokerDaemon", "jackpot", "Heuristic", "Station" };

        // ---- A) Latencia con el reloj real de cada agente (FI y PokerDaemon sin presupuesto fijo) ----
        int hilosA = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 3));
        var crono = new ConcurrentBag<(string Nombre, double Prom, double Max, long Dec)>();
        var errores = new ConcurrentBag<string>();
        var ranks = new ConcurrentBag<int>();
        var instancias = new ConcurrentBag<object>();
        var rel = Stopwatch.StartNew();
        Parallel.For(0, mesas, new ParallelOptions { MaxDegreeOfParallelism = hilosA }, m =>
        {
            var fabricas = FabricasLineup(info, conReloj: true, conArchimago: true);
            var cr = fabricas.Select(f => new Cronometro(f())).ToArray();
            instancias.Add(Instancia(cr[1]));
            var res = JugarMesaFinal(cr, nombres, 7000 + m, errores);
            ranks.Add(res);
            for (int i = 0; i < cr.Length; i++) crono.Add((nombres[i], cr[i].TotalMs, cr[i].MaxMs, cr[i].Decisiones));
        });
        Console.WriteLine($"\nA) {mesas} mesas finales de {Manos} manos (6 jugadores, solo gana el 1.o), reloj real, {hilosA} hilos, {rel.Elapsed.TotalSeconds:F1} s:");
        Console.WriteLine($"   Excepciones/timeouts/acciones invalidas reportadas por el motor: {errores.Count}");
        foreach (var e in errores.Distinct().Take(8)) Console.WriteLine("     - " + e);
        Console.WriteLine($"   {"Agente",-12} {"decisiones",10} {"prom ms",9} {"max ms",9}");
        foreach (var g in crono.GroupBy(c => c.Nombre).OrderBy(g => Array.IndexOf(nombres, g.Key)))
        {
            long dec = g.Sum(c => c.Dec);
            Console.WriteLine($"   {g.Key,-12} {dec,10} {g.Sum(c => c.Prom) / Math.Max(1, dec),9:F1} {g.Max(c => c.Max),9:F1}");
        }
        Console.WriteLine("   Contadores internos de Archimago tras las mesas: " + Contadores(instancias));
        Console.WriteLine($"   FI quedo 1.o en {ranks.Count(r => r == 1)}/{mesas} mesas (informativo; muestra demasiado pequena para concluir).");

        // ---- B) Throughput de ENTRENAMIENTO (FI/PokerDaemon con presupuesto fijo), todos los hilos ----
        int hilosB = Math.Max(1, op.Hilos > 0 ? op.Hilos : Environment.ProcessorCount);
        int mesasB = Math.Max(hilosB * 2, 24);
        double conAr = Throughput(info, mesasB, hilosB, conArchimago: true);
        double sinAr = Throughput(info, mesasB, hilosB, conArchimago: false);
        Console.WriteLine($"\nB) Throughput de entrenamiento ({mesasB} mesas, {hilosB} hilos, FI {CatalogoAgentes.SimsFI} sims, PokerDaemon {CatalogoAgentes.IteracionesPokerDaemon} it):");
        Console.WriteLine($"   con Archimago:  {conAr:F2} mesas/s");
        Console.WriteLine($"   sin Archimago (Heuristic en su lugar): {sinAr:F2} mesas/s");
        Console.WriteLine($"   Una mesa con Archimago cuesta {sinAr / Math.Max(1e-9, conAr):F1}x una mesa sin el.");
        double maxArchimago = crono.Where(c => c.Nombre == "Archimago").Select(c => c.Max).DefaultIfEmpty(0).Max();
        bool lento = maxArchimago >= 300.0;
        Console.WriteLine(errores.Count == 0 && !lento ? "\nArchimago: OK (0 errores, latencia maxima < 300 ms)"
                          : $"\nArchimago: {errores.Count} errores reportados por el motor{(lento ? $"; latencia maxima {maxArchimago:F0} ms >= 300 ms" : "")}");
        return errores.Count == 0 && !lento ? 0 : 1;
    }

    private static object Instancia(Cronometro c) =>
        typeof(Cronometro).GetField("_agente", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(c);

    private static string Constantes(InfoArchimago info)
    {
        const System.Reflection.BindingFlags bf = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static;
        var partes = new List<string>();
        foreach (var n in new[] { "DecisionBudgetMs", "DefaultRiverSolve", "ArmCount" })
        {
            var f = info.Tipo.GetField(n, bf);
            if (f != null && f.IsLiteral) partes.Add($"{n}={f.GetRawConstantValue()}");
        }
        try
        {
            var tc = info.Tipo.GetNestedType("CfrTables", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            var emb = tc?.GetProperty("Embedded", bf)?.GetValue(null);
            if (emb == null) partes.Add("CfrTables.Embedded=null (SIN blueprint embebido)");
            else partes.Add($"CfrTables.Embedded.Info=\"{tc.GetField("Info")?.GetValue(emb)}\" ({((Array)tc.GetField("Table")?.GetValue(emb))?.Length} tablas)");
        }
        catch (Exception ex) { partes.Add("CfrTables.Embedded=<" + ex.GetType().Name + ": " + ex.Message + ">"); }
        return string.Join(", ", partes);
    }

    /// <summary>Suma Cfr.FromTable/FromRules, RiverSolved e InternalErrors de las instancias usadas (contadores publicos).</summary>
    private static string Contadores(IEnumerable<object> instancias)
    {
        long tabla = 0, reglas = 0, rio = 0, internos = 0;
        foreach (var o in instancias.Where(o => o != null))
        {
            var t = o.GetType();
            var cfr = t.GetProperty("Cfr")?.GetValue(o);
            if (cfr != null)
            {
                tabla += Convert.ToInt64(cfr.GetType().GetField("FromTable")?.GetValue(cfr) ?? 0L);
                reglas += Convert.ToInt64(cfr.GetType().GetField("FromRules")?.GetValue(cfr) ?? 0L);
            }
            rio += Convert.ToInt64(t.GetField("RiverSolved")?.GetValue(o) ?? 0L);
            internos += Convert.ToInt64(t.GetProperty("InternalErrors")?.GetValue(o) ?? 0);
        }
        long total = tabla + reglas;
        return $"decisiones del blueprint CFR: {tabla} desde tabla / {reglas} desde reglas ({(total > 0 ? 100.0 * tabla / total : 0):F0}% tabla) | RiverSolved={rio} | InternalErrors={internos}";
    }

    /// <summary>Firmas (nombre y tipo) de los miembros PUBLICOS de Archimago y de los tipos de blueprint. Solo metadatos.</summary>
    private static void ListarApi(InfoArchimago info)
    {
        const System.Reflection.BindingFlags bf = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
                                                   System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly;
        foreach (var t in new[] { info.Tipo }.Concat(info.Tipo.GetNestedTypes(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                     .Where(n => n.Name == "CfrTables" || n.Name == "CfrBlueprintPolicy" || n.Name == "RuleBlueprintPolicy" || n.Name == "IBlueprintPolicy")))
        {
            Console.WriteLine("\n[" + t.FullName + "]");
            foreach (var m in t.GetMembers(bf).Where(m => !(m is System.Reflection.MethodInfo mi && mi.IsSpecialName)))
            {
                string det = m switch
                {
                    System.Reflection.MethodInfo mi => $"{(mi.IsStatic ? "static " : "")}{mi.ReturnType.Name} {mi.Name}({string.Join(", ", mi.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name))})",
                    System.Reflection.PropertyInfo pi => $"{(pi.GetMethod?.IsStatic == true ? "static " : "")}{pi.PropertyType.Name} {pi.Name} {{ {(pi.CanRead ? "get; " : "")}{(pi.CanWrite ? "set; " : "")}}}",
                    System.Reflection.FieldInfo fi => $"{(fi.IsStatic ? "static " : "")}{(fi.IsLiteral ? "const " : "")}field {fi.FieldType.Name} {fi.Name}",
                    _ => m.MemberType + " " + m.Name,
                };
                Console.WriteLine("  " + det);
            }
        }
    }

    /// <summary>Propiedades/campos publicos de tipos simples de una instancia nueva + tipos anidados (p. ej. si tiene blueprint).</summary>
    private static string Superficie(InfoArchimago info)
    {
        var inst = info.Crear();
        const System.Reflection.BindingFlags bf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public;
        var partes = new List<string>();
        foreach (var p in info.Tipo.GetProperties(bf).Where(p => p.GetIndexParameters().Length == 0 && p.CanRead && (p.PropertyType.IsPrimitive || p.PropertyType == typeof(string))))
        {
            try { partes.Add($"{p.Name}={p.GetValue(inst)}"); } catch (Exception ex) { partes.Add($"{p.Name}=<{ex.GetType().Name}>"); }
        }
        foreach (var f in info.Tipo.GetFields(bf).Where(f => f.FieldType.IsPrimitive || f.FieldType == typeof(string)))
            partes.Add($"{f.Name}={f.GetValue(inst)}");
        var anidados = info.Tipo.GetNestedTypes(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic).Select(t => t.Name);
        return (partes.Count > 0 ? string.Join(", ", partes) : "(sin propiedades simples publicas)") + " | tipos anidados: " + string.Join(", ", anidados);
    }

    /// <summary>Fabricas de la mesa de referencia: FI, Archimago (o Heuristic), PokerDaemon, jackpot, Heuristic, Station.</summary>
    private static Func<IPokerAgent>[] FabricasLineup(InfoArchimago info, bool conReloj, bool conArchimago)
    {
        var fi = CatalogoAgentes.FI_; var pd = CatalogoAgentes.PokerDaemon_;
        int sFI = conReloj ? 0 : CatalogoAgentes.SimsFI, sPD = conReloj ? 0 : CatalogoAgentes.IteracionesPokerDaemon;
        int sJP = conReloj ? 0 : CatalogoAgentes.SimsJackpot;
        return new Func<IPokerAgent>[]
        {
            () => fi.Crear(fi.ParametrosCodigo, sFI),
            conArchimago ? info.Crear : (() => new SimpleHeuristicAgent()),
            () => pd.Crear(pd.ParametrosCodigo, sPD),
            () => new jackpot(jackpot.ParametrosBase, sJP),
            () => new SimpleHeuristicAgent(),
            () => new CallingStationAgent(),
        };
    }

    private static double Throughput(InfoArchimago info, int mesas, int hilos, bool conArchimago)
    {
        string[] nombres = { "FI", conArchimago ? "Archimago" : "Heuristic2", "PokerDaemon", "jackpot", "Heuristic", "Station" };
        var errores = new ConcurrentBag<string>();
        var sw = Stopwatch.StartNew();
        Parallel.For(0, mesas, new ParallelOptions { MaxDegreeOfParallelism = hilos }, m =>
            JugarMesaFinal(FabricasLineup(info, conReloj: false, conArchimago).Select(f => f()).ToArray(), nombres, 9000 + m, errores));
        return mesas / Math.Max(0.001, sw.Elapsed.TotalSeconds);
    }

    /// <summary>Juega una mesa final completa (30 manos). Devuelve el puesto de FI (asiento 0 del arreglo).</summary>
    private static int JugarMesaFinal(IPokerAgent[] agentes, string[] nombres, int semilla, ConcurrentBag<string> errores)
    {
        var rng = new Random(semilla);
        var orden = Enumerable.Range(0, agentes.Length).OrderBy(_ => rng.Next()).ToArray();
        var mesa = new PokerTable(GameConfig.Training(seed: rng.Next()));
        foreach (int i in orden) mesa.Seat(agentes[i], nombres[i]);
        var partida = new TableMatch(mesa, MatchInfo.Standalone(Manos, MatchInfo.FinalTableQualifyingSpots, true, agentes.Length));
        HandResult mano;
        while ((mano = partida.PlayNext()) != null)
            foreach (var e in mano.Errors) errores.Add($"mano {e.HandNumber} {e.PlayerName}: {(e.IsTimeout ? "TIMEOUT " : "")}{e.Message}");
        return partida.GetStandings().First(s => s.Name == "FI").Rank;
    }
}
