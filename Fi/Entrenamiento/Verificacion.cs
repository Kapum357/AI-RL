using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using AgentsPoker.Sim;

/// <summary>
/// Autopruebas del laboratorio:
///   --verificar    rangos de FI, PokerDaemon y jackpot (baseline + 2000 vectores aleatorios reparados por agente) y constantes congeladas.
///   --prueba-humo  entrenamiento conjunto minimo en una carpeta temporal: escritura atomica, reanudacion, region AUTO-PESOS,
///                  latencia con reloj real (&lt; 300 ms) e integridad de Agents/ (jackpot y tablas Monte Carlo intactos).
/// </summary>
public static class Verificacion
{
    private const int VectoresAleatorios = 2000;
    private const double LatenciaMaxMs = 300.0;

    // =================================================================================================== --verificar

    public static int VerificarRangos(string sdkDir, OpcionesEntrenamiento op)
    {
        int fallos = 0;
        Console.WriteLine("=== Verificacion de rangos logicos ===");
        foreach (var ag in CatalogoAgentes.Todos)
        {
            var baseline = (double[])ag.ParametrosCodigo.Clone();
            var r = ag.CrearRangos(baseline);
            var errBase = r.Validar(baseline);
            int fallosAleatorios = ProbarAleatorios(r, baseline, out string primerFallo);
            var reparadoBase = r.Reparar(baseline);
            bool reparadoOk = r.Validar(reparadoBase, 1e-6).Count == 0;
            bool idaVuelta = errBase.Count > 0 || Espacio01.DeA01(Espacio01.A01(baseline, r), r).Select((v, i) => Math.Abs(v - baseline[i])).Max() < 1e-9;

            Console.WriteLine($"\n[{ag.Nombre}] {r.N} parametros | {r.Invariantes} invariantes de orden | {(ag.Entrenable ? "entrenable" : "CONGELADO en esta corrida")}");
            Console.WriteLine($"  Baseline (Agents/{ag.Archivo}): {errBase.Count} violaciones");
            foreach (var x in errBase.Take(25)) Console.WriteLine("    - " + x);
            if (r is RangosPokerDaemon rpd) foreach (var d in rpd.Discrepancias) Console.WriteLine("  Discrepancia declarada: " + d);
            Console.WriteLine($"  {VectoresAleatorios} vectores aleatorios reparados: {VectoresAleatorios - fallosAleatorios}/{VectoresAleatorios} validos{(primerFallo != null ? " | primer fallo: " + primerFallo : "")}");
            Console.WriteLine($"  Reparar(baseline) valido: {(reparadoOk ? "si" : "NO")} | conversion [0,1] reversible: {(idaVuelta ? "si" : "NO")}");

            if (fallosAleatorios > 0 || !reparadoOk || !idaVuelta) fallos++;
            // FI y PokerDaemon se entrenan: su baseline DEBE cumplir. jackpot esta congelado: sus violaciones se informan
            // (vienen de un entrenamiento previo sin cotas) pero no bloquean, porque nunca se reescribe en esta corrida.
            if (ag.Entrenable && errBase.Count > 0) fallos++;
        }

        Console.WriteLine("\n=== Archimago (Jefe Final, rival fijo congelado, caja negra) ===");
        if (op.SinArchimago) Console.WriteLine("  Omitido por --sin-archimago (degradacion explicita).");
        else
        {
            try
            {
                var info = CargadorArchimago.Cargar(sdkDir, op.DirManaged);
                Console.WriteLine($"  Carga por reflexion: OK ({info.RutaDll}; origen: {info.Origen})");
                Console.WriteLine($"  Tipo {info.Tipo.FullName} | IPokerAgent: si | IHandObserver: {(info.ImplementaObserver ? "si" : "no")} | Core del laboratorio v{info.VersionCoreCargada}" +
                                  (info.CoreDelJuego != null ? $" | Core del juego {info.CoreDelJuego}" : ""));
                var a = info.Crear();
                a.Initialize("Archimago");
                Console.WriteLine($"  Instanciacion e Initialize: OK ({info.Constructores})");
            }
            catch (ArchimagoNoDisponibleException ex)
            {
                fallos++;
                Console.WriteLine("  FALLO al cargar/instanciar Archimago:\n" + ex.Message);
            }
        }

        Console.WriteLine("\n=== Constantes congeladas (no entrenables) ===");
        Console.WriteLine($"  FI.PresupuestoSimulacionMs = {Constante(typeof(FI), "PresupuestoSimulacionMs")} ms");
        Console.WriteLine($"  PokerDaemon.PresupuestoMs  = {new PokerDaemon().PresupuestoMs} ms");
        Console.WriteLine($"  jackpot.PresupuestoMs      = {Constante(typeof(jackpot), "PresupuestoMs")} ms");
        foreach (var ag in CatalogoAgentes.Todos)
        {
            string texto = File.ReadAllText(Path.Combine(sdkDir, "Agents", ag.Archivo));
            Console.WriteLine($"  Huella protegida {ag.Archivo,-15} {Protegidos.Huella(ag.Archivo, texto).Substring(0, 16)}  ({Protegidos.Describir(ag.Archivo)})");
        }

        Console.WriteLine(fallos == 0 ? "\nVerificacion: OK" : $"\nVerificacion: {fallos} FALLOS");
        return fallos == 0 ? 0 : 1;
    }

    private static int ProbarAleatorios(IRangosAgente r, double[] baseline, out string primerFallo)
    {
        primerFallo = null;
        int fallos = 0;
        var rng = new Random(123);
        for (int t = 0; t < VectoresAleatorios; t++)
        {
            var x = new double[r.N];
            double escala = t % 2 == 0 ? 0.5 : 10.0; // perturbaciones pequenas y vectores absurdos (en anchos de rango)
            for (int i = 0; i < r.N; i++) x[i] = baseline[i] + escala * Math.Max(1e-3, r.Max[i] - r.Min[i]) * SepCma.Normal(rng);
            if (t % 50 == 7) x[rng.Next(r.N)] = t % 100 == 7 ? double.NaN : double.PositiveInfinity;
            var err = r.Validar(r.Reparar(x), 1e-6);
            if (err.Count > 0) { fallos++; primerFallo ??= $"#{t}: {err[0]}"; }
        }
        return fallos;
    }

    private static object Constante(Type t, string nombre) =>
        t.GetField(nombre, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)?.GetRawConstantValue() ?? "(no encontrado)";

    // =================================================================================================== --prueba-humo

    public static int PruebaHumo(string sdkDir, OpcionesEntrenamiento op)
    {
        var checks = new List<(string Nombre, bool Ok, string Detalle)>();
        string dirAgents = Path.Combine(sdkDir, "Agents");
        string tmp = Path.Combine(Path.GetTempPath(), "fi-prueba-humo-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        string tmpAgents = Path.Combine(tmp, "Agents"), tmpRes = Path.Combine(tmp, "resultados");
        Directory.CreateDirectory(tmpAgents);
        foreach (var f in Directory.GetFiles(dirAgents, "*.cs")) File.Copy(f, Path.Combine(tmpAgents, Path.GetFileName(f)));
        var huellasReales = CatalogoAgentes.Todos.ToDictionary(a => a.Archivo, a => Sha(Path.Combine(dirAgents, a.Archivo)));
        Console.WriteLine($"=== Prueba de humo (carpeta temporal: {tmp}) ===");

        try
        {
            // ---- (b) Escritura atomica + reanudacion del estado ----
            var baseArgs = new List<string>
            {
                "--modo", "conjunto", "--resultados", tmpRes, "--agents-dir", tmpAgents,
                "--gens-ciclo", "1", "--mesas-candidato", "2", "--mesas-val", "4", "--mesas-val-max", "8", "--mesas-cert", "2", "--max-ciclos", "1",
            };
            if (op.SinArchimago) baseArgs.Add("--sin-archimago");
            if (op.DirManaged != null) { baseArgs.Add("--dir-managed"); baseArgs.Add(op.DirManaged); }
            string rutaEstado = Path.Combine(tmpRes, "estado.json");
            int codigo1 = Entrenador.Ejecutar(baseArgs.Append("--reiniciar").ToArray());
            Arena.Configurar(!op.SinArchimago);
            var e1 = File.Exists(rutaEstado) ? EstadoEntrenamiento.Cargar(rutaEstado) : null;
            bool ok1 = codigo1 == 0 && e1 != null && e1.Ciclo == 2 && e1.Agentes.Count == 2 &&
                       e1.Agentes.All(a => a.Historial.Count == 1 && a.Cma.Generacion == 1);
            checks.Add(("Sesion 1: estado.json escrito (ciclo 1 completo)", ok1, e1 == null ? "sin estado" : $"ciclo={e1.Ciclo}, gens={string.Join("/", e1.Agentes.Select(a => a.Cma.Generacion))}"));
            string baselineFI1 = File.ReadAllText(Path.Combine(tmpRes, "baseline_FI.json"));

            int codigo2 = Entrenador.Ejecutar(baseArgs.ToArray());
            Arena.Configurar(!op.SinArchimago);
            var e2 = File.Exists(rutaEstado) ? EstadoEntrenamiento.Cargar(rutaEstado) : null;
            bool ok2 = codigo2 == 0 && e2 != null && e2.Ciclo == 3 && e2.Agentes.All(a => a.Historial.Count == 2 && a.Cma.Generacion == 2)
                       && File.ReadAllText(Path.Combine(tmpRes, "baseline_FI.json")) == baselineFI1;
            checks.Add(("Sesion 2: reanuda desde estado.json (ciclo 2, mismo baseline)", ok2, e2 == null ? "sin estado" : $"ciclo={e2.Ciclo}, gens={string.Join("/", e2.Agentes.Select(a => a.Cma.Generacion))}"));
            var restos = Directory.GetFiles(tmpRes, "*.tmp");
            checks.Add(("Escritura atomica: sin archivos .tmp huerfanos, con estado.json.bak", restos.Length == 0 && File.Exists(rutaEstado + ".bak"), $"{restos.Length} .tmp"));
            checks.Add(("historial.csv generado", File.Exists(Path.Combine(tmpRes, "historial.csv")), ""));

            // ---- (c) Region AUTO-PESOS: ida y vuelta, compilacion Roslyn, fragmentos protegidos y agente congelado ----
            var rng = new Random(77);
            foreach (var ag in new[] { CatalogoAgentes.FI_, CatalogoAgentes.PokerDaemon_ })
            {
                string ruta = Path.Combine(tmpAgents, ag.Archivo);
                var r = ag.CrearRangos(ag.ParametrosCodigo);
                var v = r.Reparar(ag.ParametrosCodigo.Select((b, i) => b + 0.3 * (r.Max[i] - r.Min[i]) * SepCma.Normal(rng)).ToArray());
                string huellaAntes = Protegidos.Huella(ag.Archivo, File.ReadAllText(ruta));
                string motivo = EscritorPesos.Escribir(ruta, ag, v, r);
                var leido = motivo == null ? EscritorPesos.Leer(ruta, ag) : null;
                bool igual = leido != null && leido.Length == v.Length && leido.Zip(v, (a, b) => a == b).All(x => x);
                bool protegido = Protegidos.Huella(ag.Archivo, File.ReadAllText(ruta)) == huellaAntes;
                string compila;
                try
                {
                    var spec = AgentLoader.Resolve(ruta, tmpAgents);
                    var avisos = AgentLoader.Warnings(ruta);
                    compila = spec.Create() != null && avisos.Count == 0 ? "ok" : "avisos: " + string.Join("; ", avisos);
                }
                catch (Exception ex) { compila = "NO compila: " + ex.Message; }
                checks.Add(($"AUTO-PESOS {ag.Nombre}: escribe, relee identico, compila (Roslyn C# 9) y no toca lo protegido",
                            motivo == null && igual && protegido && compila == "ok", motivo ?? $"igual={igual}, protegido={protegido}, compila={compila}"));

                var invalido = (double[])v.Clone();
                invalido[0] = r.Max[0] + 1.0;
                string rechazo = EscritorPesos.Escribir(ruta, ag, invalido, r);
                checks.Add(($"AUTO-PESOS {ag.Nombre}: rechaza un vector fuera de rango", rechazo != null, rechazo ?? "lo escribio"));
            }
            var jp = CatalogoAgentes.Jackpot_;
            string rechazoJp = EscritorPesos.Escribir(Path.Combine(tmpAgents, jp.Archivo), jp, jp.CrearRangos(jp.ParametrosCodigo).Reparar(jp.ParametrosCodigo), jp.CrearRangos(jp.ParametrosCodigo));
            checks.Add(("jackpot congelado: el escritor se niega a reescribirlo", rechazoJp != null, rechazoJp ?? "lo escribio"));

            // ---- (a) Latencia con reloj real (como en el torneo) ----
            InfoArchimago archimago = op.SinArchimago ? null : CargadorArchimago.Cargar(sdkDir, op.DirManaged);
            var arena = new Arena(Path.Combine(sdkDir, "Entrenamiento", "rivales"), dirAgents, FI.ParametrosBase, PokerDaemon.ParametrosBase, archimago);
            // Una mesa por lineup de validacion (incluida la mesa final con Archimago), cada agente como heroe.
            int mesasLat = Arena.LineupsValidacion.Length, hilos = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 3));
            foreach (var ag in CatalogoAgentes.Todos)
            {
                var cronos = new Cronometro[mesasLat];
                Parallel.For(0, mesasLat, new ParallelOptions { MaxDegreeOfParallelism = hilos }, m =>
                {
                    cronos[m] = new Cronometro(ag.Crear(ag.ParametrosCodigo, 0));
                    var lineup = Arena.LineupsValidacion[m];
                    arena.Jugar(cronos[m], ag.Nombre, lineup.Rivales, 4242 + m, lineup.Final);
                });
                long dec = cronos.Sum(c => c.Decisiones);
                double prom = cronos.Sum(c => c.TotalMs) / Math.Max(1, dec), max = cronos.Max(c => c.MaxMs);
                checks.Add(($"Latencia {ag.Nombre} (reloj real, {mesasLat} mesas, {dec} decisiones): prom {prom:F1} ms, max {max:F1} ms < {LatenciaMaxMs}", max < LatenciaMaxMs, ""));
            }

            // ---- Archimago: 0 errores del motor y latencia propia < 300 ms (benchmark corto en mesas finales) ----
            if (archimago != null)
            {
                int bench = op.MesasBenchmark;
                op.MesasBenchmark = 2;
                int rc = BenchmarkArchimago.Ejecutar(sdkDir, op);
                op.MesasBenchmark = bench;
                checks.Add(("Archimago: carga caja negra, 0 errores del motor y latencia < 300 ms (2 mesas finales)", rc == 0, rc == 0 ? "" : "ver salida de --probar-archimago"));
            }

            // ---- (d) Integridad de Agents/ reales: nada se modifico durante la prueba ----
            foreach (var ag in CatalogoAgentes.Todos)
                checks.Add(($"Agents/{ag.Archivo} real intacto durante la prueba", Sha(Path.Combine(dirAgents, ag.Archivo)) == huellasReales[ag.Archivo], ""));
        }
        catch (Exception ex)
        {
            checks.Add(("Excepcion durante la prueba", false, ex.GetType().Name + ": " + ex.Message));
        }
        finally
        {
            try { Directory.Delete(tmp, recursive: true); }
            catch (Exception ex) { Console.WriteLine($"[Aviso] No se pudo borrar {tmp}: {ex.Message}"); }
        }

        Console.WriteLine("\n=== Resultado de la prueba de humo ===");
        foreach (var (n, ok, d) in checks) Console.WriteLine($"  [{(ok ? "OK" : "FALLO")}] {n}{(string.IsNullOrEmpty(d) ? "" : "  (" + d + ")")}");
        int fallos = checks.Count(c => !c.Ok);
        Console.WriteLine(fallos == 0 ? "Prueba de humo: OK (carpeta temporal eliminada)" : $"Prueba de humo: {fallos} FALLOS");
        return fallos == 0 ? 0 : 1;
    }

    private static string Sha(string ruta)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(ruta)));
    }
}
