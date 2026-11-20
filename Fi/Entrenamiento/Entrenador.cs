using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

/// <summary>
/// Entrenamiento unificado (sep-CMA-ES + validacion pareada + parada por convergencia real de FI).
///   --modo solo-fi   : optimiza solo Agents/FI.cs; PokerDaemon, jackpot e integrados congelados.
///   --modo conjunto  : optimiza FI (prioritario) y, alternando por ciclo, PokerDaemon con su propio SepCma y validacion.
///                      jackpot permanece CONGELADO. La parada global depende SOLO de FI; si PokerDaemon converge o
///                      sobreajusta, congela su mejor campeon validado (sigue siendo rival) y FI continua.
/// Sin limite de tiempo por defecto (--max-horas es opcional). Ver OpcionesEntrenamiento para todos los flags.
/// </summary>
public static class Entrenador
{
    // Criterios de convergencia (identicos para FI y para el agente secundario, pero solo los de FI paran el entrenamiento).
    private const double ZPromocion = 2.0;          // mejora significativa vs campeon
    private const double ZPromocionAmpliada = 2.3;  // si se amplio la muestra (segunda mirada a los datos) se exige mas
    private const double KPeorPorLineup = 2.0;      // ningun lineup peor que el baseline en mas de 2 SE
    private const int Paciencia = 4;                // ciclos sin promocion -> meseta
    private const double PasoMinimo = 0.02;         // paso CMA normalizado -> parametros quietos
    private const double ZSobreajuste = -2.0;       // validacion claramente peor que el campeon...
    private const int CiclosSobreajuste = 2;        // ...dos ciclos seguidos -> rollback
    private const double ZCertificacion = 1.0;      // certificacion final: campeon solo si vence al baseline con z >= 1

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Contexto de una ejecucion (rutas, agentes, rangos, baselines).</summary>
    private sealed class Sesion
    {
        public OpcionesEntrenamiento Op;
        public string SdkDir, DirResultados, DirAgentsEscritura, RutaEstado;
        public List<AgenteEntrenable> Entrenados;
        public Dictionary<string, double[]> Baseline = new Dictionary<string, double[]>();
        public Dictionary<string, IRangosAgente> Rangos = new Dictionary<string, IRangosAgente>();
        public Arena Arena;
        public EstadoEntrenamiento E;
        public CancellationToken Ct;
        public string EstadoActual = "arrancando";
    }

    public static int Ejecutar(string[] args)
    {
        OpcionesEntrenamiento op;
        try { op = OpcionesEntrenamiento.Leer(args); }
        catch (ArgumentException ex) { Console.WriteLine("Argumentos invalidos: " + ex.Message); return 2; }

        string sdkDir = EncontrarSdk();
        Arena.Configurar(!op.SinArchimago); // lineups con o sin el Jefe Final (proceso entero)
        if (op.Verificar) return Verificacion.VerificarRangos(sdkDir, op);
        if (op.PruebaHumo) return Verificacion.PruebaHumo(sdkDir, op);
        if (op.ProbarArchimago) return BenchmarkArchimago.Ejecutar(sdkDir, op);

        // ---- Archimago: rival fijo y congelado, cargado como caja negra. Si no esta, se FALLA (salvo --sin-archimago). ----
        InfoArchimago archimago = null;
        if (op.SinArchimago)
            Console.WriteLine("[AVISO] --sin-archimago: DEGRADACION EXPLICITA. Se entrena y valida sin el Jefe Final; el resultado NO mide la mesa final real.");
        else
        {
            try { archimago = CargadorArchimago.Cargar(sdkDir, op.DirManaged); }
            catch (ArchimagoNoDisponibleException ex)
            {
                Console.WriteLine("No se puede entrenar con Archimago:\n" + ex.Message);
                return 2;
            }
            Console.WriteLine($"Archimago cargado como caja negra ({archimago.Origen}); IHandObserver: {(archimago.ImplementaObserver ? "si" : "no")}; " +
                              $"en {Arena.ShareArchimagoEntreno * 100:F0}% de los lineups de entrenamiento y en la validacion/certificacion (mesa final).");
        }

        var s = new Sesion
        {
            Op = op,
            SdkDir = sdkDir,
            DirResultados = op.DirResultados ?? Path.Combine(sdkDir, "Entrenamiento", "resultados"),
            DirAgentsEscritura = op.DirAgents ?? Path.Combine(sdkDir, "Agents"),
            Entrenados = op.Agentes.Select(CatalogoAgentes.Buscar).ToList(),
        };
        Directory.CreateDirectory(s.DirResultados);
        s.RutaEstado = Path.Combine(s.DirResultados, "estado.json");

        // ---- Estado: reanudar o empezar de cero ----
        EstadoEntrenamiento e = null;
        if (!op.Reiniciar && File.Exists(s.RutaEstado)) e = EstadoEntrenamiento.Cargar(s.RutaEstado);
        if (e != null)
        {
            if (e.ConArchimago == op.SinArchimago)
            {
                Console.WriteLine($"El estado guardado se entreno {(e.ConArchimago ? "CON" : "SIN")} Archimago, pero esta ejecucion es {(op.SinArchimago ? "SIN" : "CON")} Archimago.\n" +
                                  "Usa la misma configuracion para reanudar o --reiniciar para empezar de cero.");
                return 2;
            }
            var guardados = e.Agentes.Select(a => a.Nombre).ToList();
            if (e.Modo != op.Modo || !guardados.SequenceEqual(op.Agentes))
            {
                Console.WriteLine($"El estado guardado es de --modo {e.Modo} ({string.Join(",", guardados)}), no de --modo {op.Modo} ({string.Join(",", op.Agentes)}).\n" +
                                  "Usa el mismo modo para reanudar o --reiniciar para empezar de cero.");
                return 2;
            }
            if (e.Terminado && e.Agentes.All(a => a.Cert != null))
            {
                Console.WriteLine($"El entrenamiento ya habia terminado: {e.MotivoParada}. Usa --reiniciar para empezar de cero.");
                CargarBaselines(s, crear: false);
                Informe.Escribir(e, s.Entrenados, s.Rangos, s.DirResultados);
                return 0;
            }
        }

        // Baselines fijos de la corrida: se toman de Agents/*.cs al empezar de cero; al reanudar se leen del disco.
        string error = CargarBaselines(s, crear: e == null);
        if (error != null) { Console.WriteLine(error); return 2; }

        s.Arena = new Arena(Path.Combine(sdkDir, "Entrenamiento", "rivales"), Path.Combine(sdkDir, "Agents"),
                            s.Baseline["FI"], s.Baseline["PokerDaemon"], archimago, op.Hilos);

        using var cts = new CancellationTokenSource();
        s.Ct = cts.Token;
        Console.CancelKeyPress += (_, ev) => { ev.Cancel = true; cts.Cancel(); Console.WriteLine("\n[Ctrl+C] Guardando y saliendo..."); };

        if (e == null) e = CrearEstado(s);
        s.E = e;
        s.Arena.CampeonFI = e.Agente("FI").Campeon;
        s.Arena.CampeonPD = e.Agente("PokerDaemon")?.Campeon ?? s.Baseline["PokerDaemon"];

        return Bucle(s);
    }

    // =================================================================================================== preparacion

    private static string CargarBaselines(Sesion s, bool crear)
    {
        // PokerDaemon siempre tiene baseline: en solo-fi es el rival congelado "PokerDaemon_base/camp".
        foreach (var ag in new[] { CatalogoAgentes.FI_, CatalogoAgentes.PokerDaemon_ })
        {
            string ruta = Path.Combine(s.DirResultados, $"baseline_{ag.Nombre}.json");
            if (crear || !File.Exists(ruta)) EstadoEntrenamiento.GuardarVector(ruta, (double[])ag.ParametrosCodigo.Clone());
            var b = EstadoEntrenamiento.CargarVector(ruta);
            if (b == null || b.Length != ag.Total) return $"{Path.GetFileName(ruta)} no tiene {ag.Total} valores.";
            var r = ag.CrearRangos(b);
            var err = r.Validar(b);
            if (err.Count > 0) return $"El baseline de {ag.Nombre} no cumple sus rangos:\n  " + string.Join("\n  ", err.Take(20));
            s.Baseline[ag.Nombre] = b;
            s.Rangos[ag.Nombre] = r;
        }
        return null;
    }

    private static EstadoEntrenamiento CrearEstado(Sesion s)
    {
        var e = new EstadoEntrenamiento { Modo = s.Op.Modo, SemillaBase = 20261119, Ciclo = 1, ConArchimago = !s.Op.SinArchimago };
        Console.WriteLine($"Calibrando velocidad de esta maquina ({Environment.ProcessorCount} hilos)...");
        foreach (var ag in s.Entrenados)
        {
            var b = s.Baseline[ag.Nombre];
            var r = s.Rangos[ag.Nombre];
            double mps = s.Arena.MedirThroughput(ag, b, Math.Max(24, Environment.ProcessorCount * 4));
            var sigma = Enumerable.Repeat(0.15, r.N).ToArray();
            var cma = SepCma.Crear(Espacio01.A01(b, r), sigma);
            int mesas = s.Op.MesasPorCandidato ?? Clamp((int)Math.Round(mps * 90.0 / cma.Lambda), 16, 96);
            double segPorGen = cma.Lambda * mesas / mps;
            var ea = new EstadoAgente
            {
                Nombre = ag.Nombre,
                Cma = cma,
                Campeon = (double[])b.Clone(),
                MesasPorCandidato = mesas,
                MesasPorSegundo = mps,
                GensPorCiclo = s.Op.GensPorCiclo ?? Clamp((int)Math.Round(s.Op.MinutosCiclo * 60.0 / segPorGen), 2, 60),
            };
            e.Agentes.Add(ea);
            Console.WriteLine($"  {ag.Nombre}: {mps:F1} mesas/s -> {r.N} parametros, lambda {cma.Lambda}, {mesas} mesas por candidato, " +
                              $"{ea.GensPorCiclo} generaciones por ciclo (~{segPorGen:F0} s cada una)");
        }
        e.Guardar(s.RutaEstado);
        return e;
    }

    // =================================================================================================== bucle principal

    private static int Bucle(Sesion s)
    {
        var e = s.E;
        var op = s.Op;
        var relojSesion = Stopwatch.StartNew();
        double limiteMin = op.MaxHoras.HasValue ? op.MaxHoras.Value * 60.0 : double.PositiveInfinity;
        string techo = op.MaxHoras.HasValue ? $"techo {op.MaxHoras.Value:F1} h" : "sin limite de tiempo (convergencia real de FI)";
        Console.WriteLine($"=== ENTRENAMIENTO UNIFICADO | --modo {e.Modo} | agentes: {string.Join(" + ", s.Entrenados.Select(a => a.Nombre))} | " +
                          $"jackpot CONGELADO | ciclo {e.Ciclo} | {techo} ===");
        using var latido = new Timer(_ => Console.WriteLine(
            $"[latido {DateTime.Now:HH:mm:ss}] ciclo {e.Ciclo} | {s.EstadoActual} | sesion {relojSesion.Elapsed.TotalMinutes:F0} min"), null, 60_000, 60_000);

        double minutosUltimoCiclo = EstimarMinutosCiclo(s);
        bool pausa = false, porTecho = false;
        int ciclosSesion = 0;
        try
        {
            while (!e.Terminado)
            {
                bool inicioDeCiclo = e.Agentes.All(a => a.GenEnCiclo == 0);
                if (op.MaxCiclos.HasValue && ciclosSesion >= op.MaxCiclos.Value && inicioDeCiclo)
                {
                    pausa = true;
                    Console.WriteLine($"\n=== Pausa: --max-ciclos {op.MaxCiclos.Value} alcanzado en esta sesion (reanudable con el mismo comando) ===");
                    break;
                }
                if (op.MaxHoras.HasValue && inicioDeCiclo &&
                    limiteMin - relojSesion.Elapsed.TotalMinutes < minutosUltimoCiclo + EstimarMinutosCert(s))
                {
                    pausa = porTecho = true;
                    e.MotivoParada = $"Techo opcional de tiempo ({op.MaxHoras.Value:F1} h) antes de converger; se certifica lo mejor y se puede reanudar";
                    Console.WriteLine($"\n=== {e.MotivoParada} ===");
                    break;
                }

                var relojCiclo = Stopwatch.StartNew();
                foreach (var ea in e.Agentes) ea.Cert = null; // una certificacion de pausa queda obsoleta al seguir entrenando
                // ---- Generaciones del ciclo: FI primero (prioritario), luego el secundario si no esta congelado ----
                for (int k = 0; k < s.Entrenados.Count; k++)
                {
                    var ea = e.Agente(s.Entrenados[k].Nombre);
                    if (ea.CongeladoLocal) continue;
                    while (ea.GenEnCiclo < ea.GensPorCiclo) Generacion(s, s.Entrenados[k], ea, k);
                }

                // ---- Validacion pareada de cada agente activo (mismas semillas para candidato, campeon y baseline) ----
                var registros = new List<(AgenteEntrenable Ag, EstadoAgente Ea, RegistroCiclo Reg)>();
                for (int k = 0; k < s.Entrenados.Count; k++)
                {
                    var ea = e.Agente(s.Entrenados[k].Nombre);
                    if (ea.CongeladoLocal) continue;
                    registros.Add((s.Entrenados[k], ea, ValidarCiclo(s, s.Entrenados[k], ea, k, relojSesion)));
                }

                // ---- Criterios de parada: globales SOLO de FI; locales del secundario ----
                foreach (var (ag, ea, reg) in registros)
                {
                    string motivo = CriterioParada(s, ag, ea);
                    if (motivo == null) continue;
                    if (ag.Nombre == "FI")
                    {
                        e.Terminado = true;
                        e.MotivoParada = motivo;
                        Console.WriteLine($"\n=== PARADA (FI): {motivo} ===");
                    }
                    else
                    {
                        ea.CongeladoLocal = true;
                        ea.MotivoCongelado = motivo;
                        Console.WriteLine($"\n=== {ag.Nombre} CONGELADO localmente: {motivo}. Su campeon (ciclo {ea.CicloCampeon}) sigue como rival; FI continua. ===");
                    }
                }

                foreach (var ea in e.Agentes) { ea.GenEnCiclo = 0; ea.FitnessCiclo.Clear(); }
                if (!e.Terminado) e.Ciclo++;
                ciclosSesion++;
                e.Guardar(s.RutaEstado);
                Informe.EscribirHistorialCsv(e, s.DirResultados);
                minutosUltimoCiclo = Math.Max(minutosUltimoCiclo * 0.5, relojCiclo.Elapsed.TotalMinutes);
                if (op.Push)
                    Git.Publicar(s.SdkDir, RutasPublicables(s, false),
                        "Entrenamiento: ciclo " + registros.First().Reg.Ciclo + " " +
                        string.Join(" | ", registros.Select(r => $"{r.Ag.Nombre} {r.Reg.Estado} (vs baseline {Pct(r.Reg.VsBaseline.DiffMedia)})")));
            }

            if (e.Terminado || porTecho)
            {
                // ---- Certificacion final con el reloj real de cada agente y semillas jamas usadas ----
                s.EstadoActual = "certificando";
                for (int k = 0; k < s.Entrenados.Count; k++)
                    if (e.Agente(s.Entrenados[k].Nombre).Cert == null) Certificar(s, s.Entrenados[k], e.Agente(s.Entrenados[k].Nombre), k);
            }
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("Interrumpido. El estado quedo guardado; vuelve a correr el mismo comando para reanudar.");
        }
        finally
        {
            e.MinutosTotales += relojSesion.Elapsed.TotalMinutes;
            try { e.Guardar(s.RutaEstado); }
            catch (Exception ex) { Console.WriteLine("[Aviso] No se pudo guardar el estado final: " + ex.Message); }
        }

        if (e.Agentes.All(a => a.Cert != null))
        {
            Informe.Escribir(e, s.Entrenados, s.Rangos, s.DirResultados);
            if (op.Push)
                Git.Publicar(s.SdkDir, RutasPublicables(s, true),
                    $"Entrenamiento {(e.Terminado ? "TERMINADO" : "PAUSADO")}: {e.MotivoParada} | " +
                    string.Join(" | ", e.Agentes.Select(a => $"{a.Nombre}: {a.Cert.Elegido}{(a.Cert.Escrito ? " (escrito)" : "")}")));
        }
        return 0;
    }

    private static void Generacion(Sesion s, AgenteEntrenable ag, EstadoAgente ea, int indice)
    {
        var e = s.E;
        var r = s.Rangos[ag.Nombre];
        s.EstadoActual = $"entrenando {ag.Nombre} gen {ea.GenEnCiclo + 1}/{ea.GensPorCiclo}";
        int semillaGen = unchecked(e.SemillaBase + indice * 7_777_777 + ea.Cma.Generacion * 1_009 + 1);
        var rng = new Random(semillaGen);
        var puntos01 = ea.Cma.Muestrear(rng);
        // Se evalua el punto REPARADO, pero CMA-ES aprende con la muestra original: actualizar con los puntos reparados
        // encoge la varianza de las coordenadas con invariantes y frenaria el aprendizaje.
        var thetas = new double[puntos01.Length][];
        var penalizacion = new double[puntos01.Length];
        for (int k = 0; k < puntos01.Length; k++)
        {
            thetas[k] = r.Reparar(Espacio01.DeA01(puntos01[k], r));
            var reparado01 = Espacio01.A01(thetas[k], r);
            double sq = 0;
            for (int i = 0; i < reparado01.Length; i++) { double d = reparado01[i] - puntos01[k][i]; sq += d * d; }
            penalizacion[k] = 2.0 * sq / reparado01.Length; // empuja la distribucion hacia la zona factible
        }
        var fitness = s.Arena.EvaluarGeneracion(ag, thetas, ea.MesasPorCandidato, semillaGen, s.Ct);
        ea.Cma.Actualizar(puntos01, fitness.Select((f, k) => f - penalizacion[k]).ToArray());
        ea.GenEnCiclo++;
        double mejorMedia = fitness.OrderByDescending(f => f).Take(ea.Cma.Lambda / 2).Average();
        ea.FitnessCiclo.Add(mejorMedia);
        e.Guardar(s.RutaEstado);
        Console.WriteLine($"[ciclo {e.Ciclo} {ag.Nombre} gen {ea.GenEnCiclo}/{ea.GensPorCiclo}] fitness top-mu {mejorMedia:F3} | " +
                          $"paso medio {ea.Cma.PasoMedio():F3} max {ea.Cma.PasoMaximo():F3}");
    }

    private static RegistroCiclo ValidarCiclo(Sesion s, AgenteEntrenable ag, EstadoAgente ea, int indice, Stopwatch relojSesion)
    {
        var e = s.E;
        var r = s.Rangos[ag.Nombre];
        var baseline = s.Baseline[ag.Nombre];
        s.EstadoActual = $"validando {ag.Nombre}";
        var candidato = r.Reparar(Espacio01.DeA01(ea.Cma.Media, r));
        int semillaVal = unchecked(e.SemillaBase * 3 + indice * 5_555_557 + e.Ciclo * 15_485_863);
        var acc = Arena.NuevoAcumulador(3);
        var vectores = new[] { candidato, ea.Campeon, baseline };
        var nombres = Arena.NombresValidacion;
        s.Arena.JugarValidacion(ag, vectores, ag.SimsEntreno, semillaVal, 0, s.Op.MesasValIni, acc, s.Ct);
        var vsCamp = Pareada.Calcular(acc[0], acc[1], nombres);
        double umbralZ = ZPromocion;
        if (vsCamp.Z >= 1.0 && vsCamp.Z < 2.5 && s.Op.MesasValMax > s.Op.MesasValIni)
        {
            umbralZ = ZPromocionAmpliada;
            Console.WriteLine($"  {ag.Nombre}: resultado dudoso (z={vsCamp.Z:F2}); ampliando a {s.Op.MesasValMax} mesas por lineup...");
            s.Arena.JugarValidacion(ag, vectores, ag.SimsEntreno, semillaVal, s.Op.MesasValIni, s.Op.MesasValMax, acc, s.Ct);
            vsCamp = Pareada.Calcular(acc[0], acc[1], nombres);
        }
        var vsBase = Pareada.Calcular(acc[0], acc[2], nombres);

        var reg = new RegistroCiclo
        {
            Ciclo = e.Ciclo,
            Minutos = e.MinutosTotales + relojSesion.Elapsed.TotalMinutes,
            FitnessEntreno = ea.FitnessCiclo.Count > 0 ? ea.FitnessCiclo.Average() : 0,
            PasoMedio = ea.Cma.PasoMedio(),
            PasoMax = ea.Cma.PasoMaximo(),
            MesasPorLineup = acc[0][0].Count,
            VsCampeon = vsCamp,
            VsBaseline = vsBase,
        };

        bool promover = vsCamp.Z >= umbralZ && !vsBase.AlgunLineupPeor(KPeorPorLineup) && r.Validar(candidato, 1e-6).Count == 0;
        if (promover)
        {
            ea.Campeon = candidato;
            if (ag.Nombre == "FI") s.Arena.CampeonFI = candidato; else s.Arena.CampeonPD = candidato;
            ea.CicloCampeon = e.Ciclo;
            ea.Promociones++;
            ea.CiclosSinPromocion = 0;
            ea.ConsecutivosPeores = 0;
            reg.Promovido = true;
            reg.Estado = "NUEVO_CAMPEON";
        }
        else
        {
            ea.CiclosSinPromocion++;
            ea.ConsecutivosPeores = vsCamp.Z <= ZSobreajuste ? ea.ConsecutivosPeores + 1 : 0;
            reg.Estado = vsCamp.Z <= ZSobreajuste ? $"PEOR_QUE_CAMPEON ({ea.ConsecutivosPeores}/{CiclosSobreajuste})" : $"MESETA ({ea.CiclosSinPromocion}/{Paciencia})";
        }
        ea.Historial.Add(reg);
        Console.WriteLine($"  Ciclo {e.Ciclo} {ag.Nombre}: vs campeon {Pct(vsCamp.DiffMedia)} (z={vsCamp.Z:F2}) | vs baseline {Pct(vsBase.DiffMedia)} (z={vsBase.Z:F2}) -> {reg.Estado}");
        for (int l = 0; l < nombres.Count; l++)
            Console.WriteLine($"    {nombres[l],-52} cand {vsBase.ClasifA[l] * 100,5:F1}%  base {vsBase.ClasifB[l] * 100,5:F1}%  ({Pct(vsBase.Diff[l])} ± {vsBase.SE[l] * 100:F1})");
        return reg;
    }

    /// <summary>Motivo de parada (o null). Ante sobreajuste hace rollback de la media de CMA-ES al campeon.</summary>
    private static string CriterioParada(Sesion s, AgenteEntrenable ag, EstadoAgente ea)
    {
        if (ea.ConsecutivosPeores >= CiclosSobreajuste)
        {
            ea.Cma.Media = Espacio01.A01(ea.Campeon, s.Rangos[ag.Nombre]); // rollback completo al campeon
            return $"Sobreajuste: la validacion fue peor que el campeon {CiclosSobreajuste} ciclos seguidos (rollback al campeon del ciclo {ea.CicloCampeon})";
        }
        if (ea.CiclosSinPromocion >= Paciencia)
            return $"Convergencia por meseta: {Paciencia} ciclos sin mejora significativa (z >= {ZPromocion})";
        if (ea.Cma.PasoMaximo() < PasoMinimo)
            return $"Convergencia: el paso del optimizador bajo de {PasoMinimo} (parametros estables)";
        return null;
    }

    private static void Certificar(Sesion s, AgenteEntrenable ag, EstadoAgente ea, int indice)
    {
        var reloj = Stopwatch.StartNew();
        var baseline = s.Baseline[ag.Nombre];
        var r = s.Rangos[ag.Nombre];
        bool distinto = ea.Campeon.Where((v, i) => Math.Abs(v - baseline[i]) > 1e-9).Any();
        if (!distinto)
        {
            Console.WriteLine($"\n{ag.Nombre}: ningun candidato supero al baseline; se queda el original (no hace falta certificar).");
            ea.Cert = new Certificacion { Elegido = "baseline", Nota = "ningun candidato fue promovido" };
            return;
        }
        int mesas = s.Op.MesasCert;
        Console.WriteLine($"\nCertificacion final de {ag.Nombre}: campeon vs baseline, {mesas} mesas por lineup, reloj real, semillas nuevas...");
        var acc = Arena.NuevoAcumulador(2);
        int semilla = unchecked(900_000_007 + indice * 3_333_331 + s.E.Ciclo * 15_485_867);
        s.Arena.JugarValidacion(ag, new[] { ea.Campeon, baseline }, 0, semilla, 0, mesas, acc, s.Ct);
        var p = Pareada.Calcular(acc[0], acc[1], Arena.NombresValidacion);
        var cert = new Certificacion { MesasPorLineup = mesas, CampeonVsBaseline = p, Elegido = p.Z >= ZCertificacion ? "campeon" : "baseline" };
        if (cert.Elegido == "campeon")
        {
            string motivo = EscritorPesos.Escribir(Path.Combine(s.DirAgentsEscritura, ag.Archivo), ag, ea.Campeon, r);
            cert.Escrito = motivo == null;
            cert.Nota = motivo == null ? $"escrito en Agents/{ag.Archivo}" : "NO escrito: " + motivo;
            if (motivo != null) cert.Elegido = "baseline";
        }
        else cert.Nota = $"z < {ZCertificacion}: ante la duda se queda el baseline";
        cert.Minutos = reloj.Elapsed.TotalMinutes;
        ea.Cert = cert;
        Console.WriteLine($"  {ag.Nombre} campeon vs baseline: {Pct(p.DiffMedia)} ± {p.SEMedia * 100:F1} (z={p.Z:F2}) -> se queda el {cert.Elegido} ({cert.Nota})");
    }

    // =================================================================================================== utilidades

    private static string[] RutasPublicables(Sesion s, bool incluirAgentes)
    {
        var rutas = new List<string> { s.DirResultados };
        if (incluirAgentes) rutas.AddRange(s.Entrenados.Where(a => a.Entrenable).Select(a => Path.Combine(s.DirAgentsEscritura, a.Archivo)));
        return rutas.ToArray();
    }

    private static double EstimarMinutosCiclo(Sesion s)
    {
        double total = 0;
        foreach (var ea in s.E.Agentes.Where(a => !a.CongeladoLocal))
        {
            double mps = Math.Max(0.1, ea.MesasPorSegundo);
            total += ea.GensPorCiclo * ea.Cma.Lambda * ea.MesasPorCandidato / mps / 60.0
                   + 3.0 * Arena.LineupsValidacion.Length * s.Op.MesasValMax / mps / 60.0;
        }
        return total;
    }

    private static double EstimarMinutosCert(Sesion s) =>
        s.E.Agentes.Sum(a => 2.0 * Arena.LineupsValidacion.Length * s.Op.MesasCert / Math.Max(0.1, a.MesasPorSegundo / 6.0) / 60.0) + 2.0;

    public static string Pct(double d) => (d >= 0 ? "+" : "") + (d * 100).ToString("F1", Inv) + "%";

    private static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);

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

/// <summary>Flags de la linea de comandos del entrenamiento.</summary>
public sealed class OpcionesEntrenamiento
{
    public string Modo;                          // "solo-fi" | "conjunto"
    public List<string> Agentes;                 // agentes entrenados (FI siempre primero)
    public double? MaxHoras;                     // null = sin limite (por defecto)
    public int MesasCert = 250;
    public bool Push, Reiniciar, Verificar, PruebaHumo;
    public double MinutosCiclo = 20.0;
    public int MesasValIni = 150, MesasValMax = 600;
    public int? GensPorCiclo, MesasPorCandidato, MaxCiclos;
    public string DirResultados, DirAgents, DirManaged;
    public bool SinArchimago, ProbarArchimago, ApiArchimago;
    public int MesasBenchmark = 10;
    public int Hilos;

    public static readonly string[] FlagsEntrenamiento = { "--entrenar", "--modo", "--agentes", "--v2", "--verificar", "--prueba-humo", "--probar-archimago" };

    public static bool EsEntrenamiento(string[] args) =>
        args.Any(a => FlagsEntrenamiento.Any(f => f.Equals(a, StringComparison.OrdinalIgnoreCase)));

    public static OpcionesEntrenamiento Leer(string[] args)
    {
        var op = new OpcionesEntrenamiento
        {
            Push = Tiene(args, "--push"),
            Reiniciar = Tiene(args, "--reiniciar"),
            Verificar = Tiene(args, "--verificar"),
            PruebaHumo = Tiene(args, "--prueba-humo"),
            MesasCert = (int)Num(args, "--mesas-cert", 250),
            MinutosCiclo = Num(args, "--minutos-ciclo", 20.0),
            MesasValIni = (int)Num(args, "--mesas-val", 150),
            MesasValMax = (int)Num(args, "--mesas-val-max", 600),
            Hilos = (int)Num(args, "--hilos", 0),
            DirResultados = Texto(args, "--resultados"),
            DirAgents = Texto(args, "--agents-dir"),
            DirManaged = Texto(args, "--dir-managed"),
            SinArchimago = Tiene(args, "--sin-archimago"),
            ProbarArchimago = Tiene(args, "--probar-archimago"),
            ApiArchimago = Tiene(args, "--api-archimago"),
            MesasBenchmark = (int)Num(args, "--mesas-bench", 10),
        };
        if (Texto(args, "--max-horas") != null) op.MaxHoras = Num(args, "--max-horas", 0);
        if (Texto(args, "--gens-ciclo") != null) op.GensPorCiclo = (int)Num(args, "--gens-ciclo", 1);
        if (Texto(args, "--mesas-candidato") != null) op.MesasPorCandidato = (int)Num(args, "--mesas-candidato", 1);
        if (Texto(args, "--max-ciclos") != null) op.MaxCiclos = (int)Num(args, "--max-ciclos", 1);

        if (op.MaxHoras.HasValue && op.MaxHoras <= 0) throw new ArgumentException("--max-horas debe ser > 0 (omitelo para no tener limite).");
        if (op.MesasCert < 1 || op.MesasValIni < 2 || op.MesasValMax < op.MesasValIni) throw new ArgumentException("mesas de validacion/certificacion invalidas.");
        if (op.GensPorCiclo < 1 || op.MesasPorCandidato < 1 || op.MaxCiclos < 1) throw new ArgumentException("--gens-ciclo, --mesas-candidato y --max-ciclos deben ser >= 1.");

        // ---- Modo y agentes ----
        string modo = Texto(args, "--modo")?.ToLowerInvariant();
        string lista = Texto(args, "--agentes") ?? Texto(args, "--entrenar");
        if (modo == null && Tiene(args, "--v2")) modo = "solo-fi"; // alias heredado de EntrenadorV2
        List<string> agentes = lista?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                     .Select(n => CatalogoAgentes.Buscar(n).Nombre).Distinct().ToList();
        if (modo != null && modo != "solo-fi" && modo != "conjunto") throw new ArgumentException("--modo debe ser solo-fi o conjunto.");
        if (modo == null) modo = agentes != null && agentes.Count == 1 && agentes[0] == "FI" ? "solo-fi" : "conjunto";
        if (modo == "solo-fi")
        {
            if (agentes != null && !(agentes.Count == 1 && agentes[0] == "FI")) throw new ArgumentException("--modo solo-fi solo entrena FI.");
            agentes = new List<string> { "FI" };
        }
        else
        {
            agentes ??= new List<string> { "FI", "PokerDaemon" };
            if (!agentes.Contains("FI")) throw new ArgumentException("FI siempre se entrena: la convergencia la gobierna FI.");
            if (agentes.Count < 2) throw new ArgumentException("--modo conjunto necesita FI y al menos otro agente (p. ej. --agentes FI,PokerDaemon).");
        }
        foreach (var n in agentes)
            if (!CatalogoAgentes.Buscar(n).Entrenable) throw new ArgumentException($"{n} esta CONGELADO en esta corrida y no se puede entrenar.");
        op.Modo = modo;
        op.Agentes = agentes.OrderBy(n => n == "FI" ? 0 : 1).ToList();
        return op;
    }

    private static bool Tiene(string[] a, string f) => a.Any(x => x.Equals(f, StringComparison.OrdinalIgnoreCase));

    private static string Texto(string[] a, string f)
    {
        for (int i = 0; i < a.Length - 1; i++)
            if (a[i].Equals(f, StringComparison.OrdinalIgnoreCase) && !a[i + 1].StartsWith("--", StringComparison.Ordinal)) return a[i + 1];
        return null;
    }

    private static double Num(string[] a, string f, double defecto)
    {
        string t = Texto(a, f);
        if (t == null) return defecto;
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || double.IsNaN(v) || double.IsInfinity(v))
            throw new ArgumentException($"{f} espera un numero (recibido '{t}').");
        return v;
    }
}
