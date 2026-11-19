using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

/// <summary>
/// Entrenamiento v2 de FI: sep-CMA-ES sobre los 182 parametros (sin red neuronal) con rangos con sentido, rivales fijos
/// (jackpot + integrados), validacion pareada contra rivales no vistos y parada por convergencia.
/// Uso: dotnet run -c Release --project Entrenamiento -- --v2 [--horas 11] [--push] [--reiniciar] [--mesas-cert 250]
/// </summary>
public static class EntrenadorV2
{
    // Criterios de convergencia
    private const double ZPromocion = 2.0;          // mejora significativa vs campeon
    private const double KPeorPorLineup = 2.0;      // ningun lineup peor que el baseline en mas de 2 SE
    private const int Paciencia = 4;                // ciclos sin promocion -> meseta
    private const double PasoMinimo = 0.02;         // paso CMA normalizado -> parametros quietos
    private const double ZSobreajuste = -2.0;       // validacion claramente peor que el campeon...
    private const int CiclosSobreajuste = 2;        // ...dos ciclos seguidos -> rollback y parada
    private const int MesasValidacionInicial = 150; // por lineup
    private const int MesasValidacionMax = 600;     // por lineup (si el resultado es dudoso)
    private const double MinutosPorCiclo = 20.0;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static int Ejecutar(string[] args)
    {
        double horas = LeerDouble(args, "--horas", 11.0);
        int mesasCert = (int)LeerDouble(args, "--mesas-cert", 250);
        bool push = args.Contains("--push");
        bool reiniciar = args.Contains("--reiniciar");
        double minutosCiclo = LeerDouble(args, "--minutos-ciclo", MinutosPorCiclo);

        string sdkDir = EncontrarSdk();
        string dirV2 = Path.Combine(sdkDir, "entrenamiento-v2");
        Directory.CreateDirectory(dirV2);
        string rutaEstado = Path.Combine(dirV2, "estado.json");
        string rutaBaseline = Path.Combine(dirV2, "baseline.json");

        if (FI.TotalParametros != Rangos.N)
        {
            Console.WriteLine($"FI.cs tiene {FI.TotalParametros} parametros pero Rangos espera {Rangos.N}.");
            return 2;
        }

        // Baseline fijo para siempre (el mejor FI encontrado antes de este entrenamiento).
        if (!File.Exists(rutaBaseline)) EstadoV2.GuardarVector(rutaBaseline, (double[])FI.ParametrosBase.Clone());
        double[] baseline = EstadoV2.CargarVector(rutaBaseline);
        var rangos = new Rangos(baseline);
        var errores = rangos.Validar(baseline);
        if (errores.Count > 0)
        {
            Console.WriteLine("El baseline no cumple los rangos:\n  " + string.Join("\n  ", errores.Take(20)));
            return 2;
        }

        if (args.Contains("--verificar")) return Verificar(rangos, baseline);

        var arena = new Arena(Path.Combine(dirV2, "rivales"), Path.Combine(sdkDir, "Agents"), baseline);

        EstadoV2 e = null;
        if (!reiniciar && File.Exists(rutaEstado)) e = EstadoV2.Cargar(rutaEstado);
        if (e != null && e.Terminado && e.Cert != null)
        {
            Console.WriteLine($"El entrenamiento ya habia terminado: {e.MotivoParada}. Usa --reiniciar para empezar de cero.");
            Informe.Escribir(e, rangos, dirV2);
            return 0;
        }

        var relojSesion = Stopwatch.StartNew();
        double limiteMin = horas * 60.0;
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, ev) => { ev.Cancel = true; cts.Cancel(); Console.WriteLine("\n[Ctrl+C] Guardando y saliendo..."); };

        if (e == null)
        {
            Console.WriteLine("Calibrando velocidad de esta maquina...");
            double mesasPorSeg = arena.MedirThroughput(baseline, Math.Max(24, Environment.ProcessorCount * 6));
            var sigma = new double[Rangos.N];
            for (int i = 0; i < Rangos.N; i++) sigma[i] = 0.15;
            var cma = SepCma.Crear(A01(baseline, rangos), sigma);
            int mesas = Clamp((int)Math.Round(mesasPorSeg * 90.0 / cma.Lambda), 16, 96);
            double segPorGen = cma.Lambda * mesas / mesasPorSeg;
            e = new EstadoV2
            {
                SemillaBase = 20261118,
                Ciclo = 1,
                Cma = cma,
                Campeon = (double[])baseline.Clone(),
                MesasPorCandidato = mesas,
                MesasPorSegundo = mesasPorSeg,
                GensPorCiclo = Clamp((int)Math.Round(minutosCiclo * 60.0 / segPorGen), 2, 60),
            };
            Console.WriteLine($"  {mesasPorSeg:F1} mesas/s con {Environment.ProcessorCount} hilos -> lambda {cma.Lambda}, {mesas} mesas por candidato, " +
                              $"{e.GensPorCiclo} generaciones por ciclo (~{segPorGen:F0} s cada una)");
            e.Guardar(rutaEstado);
        }

        Console.WriteLine($"=== ENTRENAMIENTO FI v2 | ciclo {e.Ciclo} | techo de esta sesion {horas:F1} h | {Rangos.N} parametros acotados (sin red neuronal) ===");
        string estadoActual = "arrancando";
        using var latido = new Timer(_ => Console.WriteLine(
            $"[latido {DateTime.Now:HH:mm:ss}] ciclo {e.Ciclo} gen {e.GenEnCiclo}/{e.GensPorCiclo} | {estadoActual} | " +
            $"sesion {relojSesion.Elapsed.TotalMinutes:F0}/{limiteMin:F0} min"), null, 60_000, 60_000);

        // Estimacion del ciclo (entreno + validacion) y de la certificacion final (FI con reloj: ~6x mas lento).
        double segPorGenEst = e.Cma.Lambda * e.MesasPorCandidato / Math.Max(0.1, e.MesasPorSegundo);
        double minutosUltimoCiclo = e.GensPorCiclo * segPorGenEst / 60.0 + 3.0 * 4 * MesasValidacionMax / Math.Max(0.1, e.MesasPorSegundo) / 60.0;
        double minutosCert = 2.0 * Arena.LineupsValidacion.Length * mesasCert / Math.Max(0.1, e.MesasPorSegundo / 6.0) / 60.0 + 2.0;
        bool porTecho = false;
        try
        {
            while (!e.Terminado)
            {
                double restante = limiteMin - relojSesion.Elapsed.TotalMinutes;
                if (e.GenEnCiclo == 0 && restante < minutosUltimoCiclo + minutosCert)
                {
                    // No es convergencia: se certifica lo mejor que hay, pero el entrenamiento queda reanudable.
                    porTecho = true;
                    e.MotivoParada = $"Techo de tiempo de la sesion ({horas:F1} h) antes de converger; se puede reanudar con el mismo comando";
                    Console.WriteLine($"\n=== {e.MotivoParada} ===");
                    break;
                }

                var relojCiclo = Stopwatch.StartNew();
                // ---- Generaciones del ciclo ----
                arena.Campeon = e.Campeon;
                while (e.GenEnCiclo < e.GensPorCiclo)
                {
                    estadoActual = "entrenando";
                    int semillaGen = unchecked(e.SemillaBase + e.Cma.Generacion * 1_009 + 1);
                    var rng = new Random(semillaGen);
                    var puntos01 = e.Cma.Muestrear(rng);
                    // Se evalua el punto REPARADO, pero CMA-ES aprende con la muestra original: actualizar con los puntos
                    // reparados encoge la varianza de las coordenadas del orden preflop y frenaria el aprendizaje.
                    var thetas = new double[puntos01.Length][];
                    var penalizacion = new double[puntos01.Length];
                    for (int k = 0; k < puntos01.Length; k++)
                    {
                        thetas[k] = rangos.Reparar(DeA01(puntos01[k], rangos));
                        var reparado01 = A01(thetas[k], rangos);
                        double sq = 0;
                        for (int i = 0; i < reparado01.Length; i++) { double d = reparado01[i] - puntos01[k][i]; sq += d * d; }
                        penalizacion[k] = 2.0 * sq / reparado01.Length; // empuja la distribucion hacia la zona factible
                    }
                    var fitness = arena.EvaluarGeneracion(thetas, e.MesasPorCandidato, semillaGen, cts.Token);
                    var fitnessCma = fitness.Select((f, k) => f - penalizacion[k]).ToArray();
                    e.Cma.Actualizar(puntos01, fitnessCma);
                    e.GenEnCiclo++;
                    double mejorMedia = fitness.OrderByDescending(f => f).Take(e.Cma.Lambda / 2).Average();
                    e.FitnessCiclo.Add(mejorMedia);
                    e.Guardar(rutaEstado);
                    Console.WriteLine($"[ciclo {e.Ciclo} gen {e.GenEnCiclo}/{e.GensPorCiclo}] fitness top-mu {mejorMedia:F3} | " +
                                      $"paso medio {e.Cma.PasoMedio():F3} max {e.Cma.PasoMaximo():F3}");
                }

                // ---- Validacion pareada: media CMA vs campeon vs baseline (mismas mesas, semillas nuevas) ----
                estadoActual = "validando";
                var candidato = rangos.Reparar(DeA01(e.Cma.Media, rangos));
                int semillaVal = unchecked(e.SemillaBase * 3 + e.Ciclo * 15_485_863);
                var acc = Arena.NuevoAcumulador(3);
                var agentes = new[] { candidato, e.Campeon, baseline };
                arena.JugarValidacion(agentes, Arena.SimsFI, semillaVal, 0, MesasValidacionInicial, acc, cts.Token);
                var nombres = Arena.LineupsValidacion.Select(l => l.Nombre).ToList();
                var vsCamp = Pareada.Calcular(acc[0], acc[1], nombres);
                double umbralZ = ZPromocion;
                if (vsCamp.Z >= 1.0 && vsCamp.Z < 2.5)
                {
                    umbralZ = ZPromocion + 0.3; // segunda mirada a los mismos datos: se exige mas
                    Console.WriteLine($"  Resultado dudoso (z={vsCamp.Z:F2}); ampliando a {MesasValidacionMax} mesas por lineup...");
                    arena.JugarValidacion(agentes, Arena.SimsFI, semillaVal, MesasValidacionInicial, MesasValidacionMax, acc, cts.Token);
                    vsCamp = Pareada.Calcular(acc[0], acc[1], nombres);
                }
                var vsBase = Pareada.Calcular(acc[0], acc[2], nombres);

                var reg = new RegistroCiclo
                {
                    Ciclo = e.Ciclo,
                    Minutos = e.MinutosTotales + relojSesion.Elapsed.TotalMinutes,
                    FitnessEntreno = e.FitnessCiclo.Count > 0 ? e.FitnessCiclo.Average() : 0,
                    PasoMedio = e.Cma.PasoMedio(),
                    PasoMax = e.Cma.PasoMaximo(),
                    MesasPorLineup = acc[0][0].Count,
                    VsCampeon = vsCamp,
                    VsBaseline = vsBase,
                };

                bool promover = vsCamp.Z >= umbralZ && !vsBase.AlgunLineupPeor(KPeorPorLineup);
                if (promover)
                {
                    e.Campeon = candidato;
                    arena.Campeon = e.Campeon;
                    e.CicloCampeon = e.Ciclo;
                    e.Promociones++;
                    e.CiclosSinPromocion = 0;
                    e.ConsecutivosPeores = 0;
                    reg.Promovido = true;
                    reg.Estado = "NUEVO_CAMPEON";
                    EscribirFI(sdkDir, e.Campeon, rangos);
                }
                else
                {
                    e.CiclosSinPromocion++;
                    e.ConsecutivosPeores = vsCamp.Z <= ZSobreajuste ? e.ConsecutivosPeores + 1 : 0;
                    reg.Estado = vsCamp.Z <= ZSobreajuste ? $"PEOR_QUE_CAMPEON ({e.ConsecutivosPeores}/{CiclosSobreajuste})" : $"MESETA ({e.CiclosSinPromocion}/{Paciencia})";
                }
                e.Historial.Add(reg);
                Console.WriteLine($"  Ciclo {e.Ciclo}: vs campeon {Pct(vsCamp.DiffMedia)} (z={vsCamp.Z:F2}) | vs baseline {Pct(vsBase.DiffMedia)} (z={vsBase.Z:F2}) -> {reg.Estado}");
                for (int l = 0; l < nombres.Count; l++)
                    Console.WriteLine($"    {nombres[l],-52} cand {vsBase.ClasifA[l] * 100,5:F1}%  base {vsBase.ClasifB[l] * 100,5:F1}%  ({Pct(vsBase.Diff[l])} ± {vsBase.SE[l] * 100:F1})");

                // ---- Criterios de parada ----
                if (e.ConsecutivosPeores >= CiclosSobreajuste)
                {
                    e.Cma.Media = A01(e.Campeon, rangos); // rollback completo al campeon
                    Parar(e, $"Sobreajuste: la validacion fue peor que el campeon {CiclosSobreajuste} ciclos seguidos (rollback al campeon del ciclo {e.CicloCampeon})");
                }
                else if (e.CiclosSinPromocion >= Paciencia)
                    Parar(e, $"Convergencia por meseta: {Paciencia} ciclos sin mejora significativa (z >= {ZPromocion})");
                else if (e.Cma.PasoMaximo() < PasoMinimo)
                    Parar(e, $"Convergencia: el paso del optimizador bajo de {PasoMinimo} (parametros estables)");

                e.Ciclo += e.Terminado ? 0 : 1;
                e.GenEnCiclo = 0;
                e.FitnessCiclo.Clear();
                e.Guardar(rutaEstado);
                Informe.EscribirHistorialCsv(e, dirV2);
                minutosUltimoCiclo = Math.Max(minutosUltimoCiclo * 0.5, relojCiclo.Elapsed.TotalMinutes);
                if (push) Git.Publicar(sdkDir, $"Entrenamiento v2: ciclo {reg.Ciclo} {reg.Estado} (vs baseline {Pct(vsBase.DiffMedia)})");
            }

            // ---- Certificacion final con el reloj real de FI y semillas jamas usadas ----
            estadoActual = "certificando";
            Certificar(e, arena, baseline, mesasCert, cts.Token);
            EscribirFI(sdkDir, e.Cert.Elegido == "campeon" ? e.Campeon : baseline, rangos);
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("Interrumpido. El estado quedo guardado; vuelve a correr el mismo comando para reanudar.");
        }
        finally
        {
            e.MinutosTotales += relojSesion.Elapsed.TotalMinutes;
            try { e.Guardar(rutaEstado); }
            catch (Exception ex) { Console.WriteLine("[Aviso] No se pudo guardar el estado final: " + ex.Message); }
        }

        if ((e.Terminado || porTecho) && e.Cert != null)
        {
            Informe.Escribir(e, rangos, dirV2);
            if (push) Git.Publicar(sdkDir, $"Entrenamiento v2 {(e.Terminado ? "TERMINADO" : "PAUSADO")}: {e.MotivoParada} | final: {e.Cert.Elegido}");
        }
        return 0;
    }

    private static void Certificar(EstadoV2 e, Arena arena, double[] baseline, int mesas, CancellationToken ct)
    {
        var reloj = Stopwatch.StartNew();
        bool distinto = e.Campeon.Where((v, i) => Math.Abs(v - baseline[i]) > 1e-9).Any();
        var nombres = Arena.LineupsValidacion.Select(l => l.Nombre).ToList();
        if (!distinto)
        {
            Console.WriteLine("\nNingun candidato supero al baseline: se queda el FI original (no hace falta certificar).");
            e.Cert = new Certificacion { MesasPorLineup = 0, Elegido = "baseline", CampeonVsBaseline = null };
            return;
        }
        Console.WriteLine($"\nCertificacion final: campeon vs baseline, {mesas} mesas por lineup, FI con reloj real (175 ms), semillas nuevas...");
        var acc = Arena.NuevoAcumulador(2);
        arena.JugarValidacion(new[] { e.Campeon, baseline }, 0, unchecked(900_000_007 + e.Ciclo * 15_485_867), 0, mesas, acc, ct);
        var p = Pareada.Calcular(acc[0], acc[1], nombres);
        e.Cert = new Certificacion
        {
            MesasPorLineup = mesas,
            CampeonVsBaseline = p,
            Elegido = p.Z >= 1.0 ? "campeon" : "baseline", // ante la duda se queda el FI original
            Minutos = reloj.Elapsed.TotalMinutes,
        };
        Console.WriteLine($"  Campeon vs baseline: {Pct(p.DiffMedia)} ± {p.SEMedia * 100:F1} (z={p.Z:F2}) -> se queda el {e.Cert.Elegido}");
    }

    /// <summary>Autoprueba de los rangos: el baseline es valido y cualquier vector reparado tambien lo es.</summary>
    private static int Verificar(Rangos rangos, double[] baseline)
    {
        int fallos = 0;
        Console.WriteLine($"Baseline: {rangos.Validar(baseline).Count} violaciones | aristas de orden preflop exigidas: {rangos.AristasOrden}");
        if (rangos.Validar(baseline).Count > 0) fallos++;
        var rng = new Random(123);
        for (int t = 0; t < 2000; t++)
        {
            var x = new double[Rangos.N];
            double escala = t % 2 == 0 ? 0.3 : 10.0; // perturbaciones pequenas y vectores absurdos
            for (int i = 0; i < Rangos.N; i++) x[i] = baseline[i] + escala * SepCma.Normal(rng);
            var rep = rangos.Reparar(x);
            var err = rangos.Validar(rep, 1e-6);
            if (err.Count > 0) { fallos++; if (fallos < 5) Console.WriteLine($"  Fallo #{t}: {err[0]}"); }
        }
        var ida = DeA01(A01(baseline, rangos), rangos);
        double maxErr = ida.Select((v, i) => Math.Abs(v - baseline[i])).Max();
        if (maxErr > 1e-9) { fallos++; Console.WriteLine($"  Conversion [0,1] no es reversible (error {maxErr})"); }
        Console.WriteLine(fallos == 0 ? "Verificacion de rangos: OK (2000 vectores aleatorios reparados son validos)" : $"Verificacion de rangos: {fallos} fallos");
        return fallos == 0 ? 0 : 1;
    }

    private static void Parar(EstadoV2 e, string motivo)
    {
        e.Terminado = true;
        e.MotivoParada = motivo;
        Console.WriteLine($"\n=== PARADA: {motivo} ===");
    }

    private static void EscribirFI(string sdkDir, double[] theta, Rangos rangos)
    {
        var errores = rangos.Validar(theta, 1e-6);
        if (errores.Count > 0)
        {
            Console.WriteLine("  [!] No se escribe FI.cs: el vector viola los rangos -> " + errores[0]);
            return;
        }
        string ruta = Path.Combine(sdkDir, "Agents", "FI.cs");
        string texto = File.ReadAllText(ruta);
        const string ini = "// <AUTO-PESOS>", fin = "// </AUTO-PESOS>";
        int a = texto.IndexOf(ini, StringComparison.Ordinal), b = texto.IndexOf(fin, StringComparison.Ordinal);
        if (a < 0 || b <= a) throw new InvalidOperationException("FI.cs no tiene la region <AUTO-PESOS>.");
        var sb = new StringBuilder();
        sb.AppendLine(ini);
        sb.AppendLine("    // Region autogenerada por el laboratorio de entrenamiento. No editar a mano.");
        sb.AppendLine($"    internal static readonly double[] ParametrosBase = new double[{theta.Length}]");
        sb.AppendLine("    {");
        for (int i = 0; i < theta.Length; i++)
        {
            if (i % 12 == 0) sb.Append("        ");
            sb.Append(theta[i].ToString("R", Inv));
            if (i < theta.Length - 1) sb.Append(", ");
            if (i % 12 == 11 || i == theta.Length - 1) sb.AppendLine();
        }
        sb.AppendLine("    };");
        sb.Append("    " + fin);
        EscrituraSegura.Escribir(ruta, texto.Substring(0, a) + sb + texto.Substring(b + fin.Length), new UTF8Encoding(true));
    }

    // Conversion entre el espacio real de parametros y el espacio normalizado [0,1] de CMA-ES.
    private static double[] A01(double[] theta, Rangos r)
    {
        var z = new double[theta.Length];
        for (int i = 0; i < z.Length; i++)
        {
            double ancho = r.Max[i] - r.Min[i];
            z[i] = ancho < 1e-12 ? 0.5 : SepCma.Clamp01((theta[i] - r.Min[i]) / ancho);
        }
        return z;
    }

    private static double[] DeA01(double[] z, Rangos r)
    {
        var t = new double[z.Length];
        for (int i = 0; i < t.Length; i++) t[i] = r.Min[i] + SepCma.Clamp01(z[i]) * (r.Max[i] - r.Min[i]);
        return t;
    }

    public static string Pct(double d) => (d >= 0 ? "+" : "") + (d * 100).ToString("F1", Inv) + "%";

    private static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);

    private static double LeerDouble(string[] args, string nombre, double defecto)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(nombre, StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(args[i + 1], NumberStyles.Any, Inv, out double v)) return v;
        return defecto;
    }

    public static string EncontrarSdk()
    {
        foreach (var inicio in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            string dir = inicio;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "Agents", "FI.cs"))) return dir;
                foreach (var sub in new[] { "Fi", "FI" })
                    if (File.Exists(Path.Combine(dir, sub, "Agents", "FI.cs"))) return Path.Combine(dir, sub);
                dir = Path.GetDirectoryName(dir);
            }
        }
        throw new DirectoryNotFoundException("No se encontro Agents/FI.cs.");
    }
}
