using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

/// <summary>
/// Entrenamiento sep-CMA-ES con validacion pareada, promocion en 2 etapas, Sigma Boost y parada por convergencia de FI.
///   --modo solo-fi  : optimiza solo Agents/FI.cs.
///   --modo conjunto : optimiza FI y, en cada ciclo, tambien PokerDaemon (si converge se congela y FI continua).
/// El mejor campeon certificado se escribe en Agents/&lt;Agente&gt;.cs.
/// </summary>
public sealed class Entrenador
{
    private const double ZCribado = 1.2;            // etapa 1 (Fast Screen): minimo para pagar la confirmacion ampliada
    private const double ZPromocion = 2.0;          // etapa 2 (confirmacion): mejora significativa vs campeon
    private const double KPeorPorLineup = 2.0;      // ningun lineup peor que el baseline en mas de 2 SE
    private const int Paciencia = 4;                // ciclos sin promocion -> meseta
    private const int MaxReiniciosMeseta = 1;       // Sigma Boost permitidos antes de declarar la meseta definitiva
    private const double SigmaInicial = 0.15;       // paso inicial por coordenada (espacio [0,1])
    private const double SigmaBoost = 0.25;         // paso del reinicio controlado anti-meseta
    private const double PasoMinimo = 0.02;         // paso CMA normalizado -> parametros quietos
    private const double ZSobreajuste = -2.0;       // validacion claramente peor que el campeon...
    private const int CiclosSobreajuste = 2;        // ...dos ciclos seguidos -> rollback
    private const double ZCertificacion = 1.0;      // certificacion final: campeon solo si vence al baseline con z >= 1

    private readonly Opciones _op;
    private readonly string _dirResultados, _dirAgents, _rutaEstado;
    private readonly List<AgenteEntrenable> _agentes;
    private readonly Dictionary<string, double[]> _baseline = new Dictionary<string, double[]>();
    private readonly Dictionary<string, Rangos> _rangos = new Dictionary<string, Rangos>();
    private readonly Arena _arena;
    private readonly EstadoEntrenamiento _e;
    private readonly CancellationTokenSource _cts = new CancellationTokenSource();

    public Entrenador(Opciones op)
    {
        _op = op;
        string sdkDir = EncontrarSdk();
        _dirResultados = op.DirResultados ?? Path.Combine(sdkDir, "Entrenamiento", "resultados");
        _dirAgents = op.DirAgents ?? Path.Combine(sdkDir, "Agents");
        _rutaEstado = Path.Combine(_dirResultados, "estado.json");
        _agentes = op.Modo == "solo-fi"
            ? new List<AgenteEntrenable> { AgenteEntrenable.Fi }
            : new List<AgenteEntrenable> { AgenteEntrenable.Fi, AgenteEntrenable.Daemon };
        Directory.CreateDirectory(_dirResultados);

        var archimago = op.SinArchimago ? null : CargadorArchimago.Cargar(sdkDir, op.DirManaged);
        _e = !op.Reiniciar && File.Exists(_rutaEstado) ? EstadoEntrenamiento.Cargar(_rutaEstado) : null;
        if (_e != null && (_e.Modo != op.Modo || _e.ConArchimago == op.SinArchimago))
            throw new InvalidDataException($"El estado guardado es de --modo {_e.Modo} {(_e.ConArchimago ? "con" : "sin")} Archimago. Usa la misma configuracion o --reiniciar.");
        CargarBaselines(crear: _e == null);
        _arena = new Arena(sdkDir, _baseline["FI"], _baseline["PokerDaemon"], archimago, op.Hilos);
        _e ??= CrearEstado();
        _arena.CampeonFI = _e.Agente("FI").Campeon;
        _arena.CampeonPD = _e.Agente("PokerDaemon")?.Campeon ?? _baseline["PokerDaemon"];
    }

    // =================================================================================================== preparacion

    /// <summary>Baselines fijos de la corrida: se toman de Agents/*.cs al empezar de cero y se leen del disco al reanudar.</summary>
    private void CargarBaselines(bool crear)
    {
        foreach (var ag in new[] { AgenteEntrenable.Fi, AgenteEntrenable.Daemon })
        {
            string ruta = Path.Combine(_dirResultados, $"baseline_{ag.Nombre}.json");
            if (crear || !File.Exists(ruta)) EstadoEntrenamiento.GuardarVector(ruta, ag.ParametrosCodigo);
            var b = EstadoEntrenamiento.CargarVector(ruta);
            if (b == null || b.Length != ag.ParametrosCodigo.Length) throw new InvalidDataException($"{ruta} no tiene {ag.ParametrosCodigo.Length} valores.");
            var r = ag.CrearRangos(b);
            var errores = r.Validar(b);
            if (errores.Count > 0) throw new InvalidDataException($"El baseline de {ag.Nombre} no cumple sus rangos: {errores[0]}");
            _baseline[ag.Nombre] = b;
            _rangos[ag.Nombre] = r;
        }
    }

    private EstadoEntrenamiento CrearEstado()
    {
        var e = new EstadoEntrenamiento { Modo = _op.Modo, SemillaBase = 20261119, Ciclo = 1, ConArchimago = !_op.SinArchimago };
        foreach (var ag in _agentes)
        {
            var b = _baseline[ag.Nombre];
            var r = _rangos[ag.Nombre];
            double mps = _arena.MedirThroughput(ag, b, Math.Max(24, Environment.ProcessorCount * 4));
            var cma = SepCma.Crear(r.A01(b), Enumerable.Repeat(SigmaInicial, r.N).ToArray());
            int mesas = _op.MesasPorCandidato
                ?? Math.Clamp((int)Math.Round(mps * 90.0 / cma.Lambda / Arena.RotacionesEntreno), 6, 32) * Arena.RotacionesEntreno;
            double segPorGen = cma.Lambda * mesas / mps;
            e.Agentes.Add(new EstadoAgente
            {
                Nombre = ag.Nombre,
                Cma = cma,
                Campeon = (double[])b.Clone(),
                MesasPorCandidato = mesas,
                GensPorCiclo = _op.GensPorCiclo ?? Math.Clamp((int)Math.Round(_op.MinutosCiclo * 60.0 / segPorGen), 2, 60),
            });
        }
        e.Guardar(_rutaEstado);
        return e;
    }

    // =================================================================================================== bucle principal

    public void Ejecutar()
    {
        if (_e.Terminado && _e.Agentes.All(a => a.Certificado))
        {
            Console.WriteLine($"El entrenamiento ya habia terminado: {_e.MotivoParada}. Usa --reiniciar para empezar de cero.");
            return;
        }
        Console.CancelKeyPress += (_, ev) => { ev.Cancel = true; _cts.Cancel(); };
        var reloj = Stopwatch.StartNew();
        double horasUltimoCiclo = _op.MinutosCiclo / 60.0; // estimacion hasta medir el primero
        bool porTecho = false;
        try
        {
            for (int ciclos = 0; !_e.Terminado; ciclos++)
            {
                bool inicioDeCiclo = _e.Agentes.All(a => a.GenEnCiclo == 0);
                if (inicioDeCiclo && ciclos >= _op.MaxCiclos) return;
                porTecho = inicioDeCiclo && reloj.Elapsed.TotalHours + horasUltimoCiclo > _op.MaxHoras;
                if (porTecho) break;
                double inicio = reloj.Elapsed.TotalHours;
                Ciclo();
                horasUltimoCiclo = reloj.Elapsed.TotalHours - inicio;
            }
            for (int k = 0; k < _agentes.Count; k++)
                if (!_e.Agentes[k].Certificado) Certificar(_agentes[k], _e.Agentes[k], k);
        }
        catch (OperationCanceledException) { Console.WriteLine("Interrumpido. El mismo comando reanuda."); }
        finally { _e.Guardar(_rutaEstado); }
    }

    private void Ciclo()
    {
        foreach (var ea in _e.Agentes) ea.Certificado = false; // una certificacion por techo queda obsoleta al seguir entrenando
        var activos = Enumerable.Range(0, _agentes.Count).Where(k => !_e.Agentes[k].CongeladoLocal).ToList();
        foreach (int k in activos)
            while (_e.Agentes[k].GenEnCiclo < _e.Agentes[k].GensPorCiclo) Generacion(_agentes[k], _e.Agentes[k], k);
        foreach (int k in activos) ValidarCiclo(_agentes[k], _e.Agentes[k], k);
        foreach (int k in activos)
        {
            string motivo = CriterioParada(_rangos[_agentes[k].Nombre], _e.Agentes[k]);
            if (motivo == null) continue;
            Console.WriteLine($"{_agentes[k].Nombre}: {motivo}");
            if (k == 0) { _e.Terminado = true; _e.MotivoParada = motivo; } // FI gobierna la parada global
            else _e.Agentes[k].CongeladoLocal = true;
        }
        foreach (var ea in _e.Agentes) ea.GenEnCiclo = 0;
        if (!_e.Terminado) _e.Ciclo++;
        _e.Guardar(_rutaEstado);
    }

    private void Generacion(AgenteEntrenable ag, EstadoAgente ea, int indice)
    {
        var r = _rangos[ag.Nombre];
        int semillaGen = unchecked(_e.SemillaBase + indice * 7_777_777 + ea.Cma.Generacion * 1_009 + 1);
        var puntos01 = ea.Cma.Muestrear(new Random(semillaGen));
        // Se evalua el punto REPARADO, pero CMA-ES aprende con la muestra original: actualizar con los puntos reparados
        // encoge la varianza de las coordenadas con invariantes y frenaria el aprendizaje.
        var thetas = puntos01.Select(p => r.Reparar(r.DeA01(p))).ToArray();
        var fitness = _arena.EvaluarGeneracion(ag, thetas, ea.MesasPorCandidato, semillaGen, _cts.Token);
        // La penalizacion empuja la distribucion hacia la zona factible.
        var penalizado = fitness.Select((f, k) => f - 2.0 * r.A01(thetas[k]).Zip(puntos01[k], (x, y) => (x - y) * (x - y)).Sum() / r.N).ToArray();
        ea.Cma.Actualizar(puntos01, penalizado);
        ea.GenEnCiclo++;
        _e.Guardar(_rutaEstado);
        Console.WriteLine($"[ciclo {_e.Ciclo} {ag.Nombre} gen {ea.GenEnCiclo}/{ea.GensPorCiclo}] fitness {fitness.Average():F3}");
    }

    // =================================================================================================== validacion y parada

    /// <summary>Validacion pareada del candidato contra el campeon y el baseline; promueve en 2 etapas.</summary>
    private void ValidarCiclo(AgenteEntrenable ag, EstadoAgente ea, int indice)
    {
        var r = _rangos[ag.Nombre];
        var bloques = _arena.BloquesValidacion;
        var candidato = r.Reparar(r.DeA01(ea.Cma.Media));
        var vectores = new[] { candidato, ea.Campeon, _baseline[ag.Nombre] };
        int semilla = unchecked(_e.SemillaBase * 3 + indice * 5_555_557 + _e.Ciclo * 15_485_863);
        var acc = _arena.NuevoAcumulador(3);

        _arena.JugarValidacion(ag, vectores, ag.Sims, semilla, 0, _op.MesasValIni, acc, _cts.Token);
        var vsCamp = new Pareada(acc[0], acc[1], bloques);
        bool pasaCribado = vsCamp.Z >= ZCribado;
        if (pasaCribado && _op.MesasValMax > _op.MesasValIni)
        {
            _arena.JugarValidacion(ag, vectores, ag.Sims, semilla, _op.MesasValIni, _op.MesasValMax, acc, _cts.Token);
            vsCamp = new Pareada(acc[0], acc[1], bloques);
        }
        bool regresion = new Pareada(acc[0], acc[2], bloques).AlgunLineupPeor(KPeorPorLineup);

        bool promovido = pasaCribado && vsCamp.Z >= ZPromocion && !regresion && r.Validar(candidato, 1e-6).Count == 0;
        if (promovido)
        {
            ea.Campeon = candidato;
            if (ag.Nombre == "FI") _arena.CampeonFI = candidato; else _arena.CampeonPD = candidato;
            ea.CiclosSinPromocion = 0;
            ea.ConsecutivosPeores = 0;
        }
        else
        {
            ea.CiclosSinPromocion++;
            ea.ConsecutivosPeores = vsCamp.Z <= ZSobreajuste ? ea.ConsecutivosPeores + 1 : 0;
        }
        Console.WriteLine($"Ciclo {_e.Ciclo} {ag.Nombre}: vs campeon {vsCamp.DiffMedia * 100:F1}% (z={vsCamp.Z:F2}) -> " +
                          (promovido ? "NUEVO CAMPEON" : $"sin promocion ({ea.CiclosSinPromocion}/{Paciencia})"));
    }

    /// <summary>
    /// Motivo de parada (o null). Ante sobreajuste hace rollback de la media de CMA-ES al campeon; ante la primera meseta gasta el
    /// unico Sigma Boost y sigue.
    /// </summary>
    private static string CriterioParada(Rangos r, EstadoAgente ea)
    {
        if (ea.ConsecutivosPeores >= CiclosSobreajuste)
        {
            ea.Cma.Media = r.A01(ea.Campeon);
            return $"sobreajuste, peor que el campeon {CiclosSobreajuste} ciclos seguidos (rollback)";
        }
        if (ea.CiclosSinPromocion >= Paciencia)
        {
            if (ea.ReiniciosMeseta >= MaxReiniciosMeseta) return $"convergencia por meseta, {Paciencia} ciclos sin promocion tras el Sigma Boost";
            ReiniciarConSigmaBoost(r, ea);
            return null;
        }
        return ea.Cma.PasoMaximo() < PasoMinimo ? $"convergencia, el paso del optimizador bajo de {PasoMinimo}" : null;
    }

    /// <summary>CMA-ES nuevo desde el mejor campeon con paso ampliado. Conserva el contador de generaciones para no repetir semillas.</summary>
    private static void ReiniciarConSigmaBoost(Rangos r, EstadoAgente ea)
    {
        int generacion = ea.Cma.Generacion;
        ea.Cma = SepCma.Crear(r.A01(ea.Campeon), Enumerable.Repeat(SigmaBoost, r.N).ToArray(), ea.Cma.Lambda);
        ea.Cma.Generacion = generacion;
        ea.ReiniciosMeseta++;
        ea.CiclosSinPromocion = 0;
        ea.ConsecutivosPeores = 0;
        Console.WriteLine($"{ea.Nombre}: meseta; Sigma Boost desde el campeon.");
    }

    /// <summary>Reloj real y semillas nunca usadas: escribe Agents/&lt;Agente&gt;.cs solo si el campeon vence al baseline.</summary>
    private void Certificar(AgenteEntrenable ag, EstadoAgente ea, int indice)
    {
        var baseline = _baseline[ag.Nombre];
        string resultado = "se queda el baseline";
        if (ea.Campeon.Where((v, i) => Math.Abs(v - baseline[i]) > 1e-9).Any())
        {
            var acc = _arena.NuevoAcumulador(2);
            int semilla = unchecked(900_000_007 + indice * 3_333_331 + _e.Ciclo * 15_485_867);
            _arena.JugarValidacion(ag, new[] { ea.Campeon, baseline }, 0, semilla, 0, _op.MesasCert, acc, _cts.Token);
            double z = new Pareada(acc[0], acc[1], _arena.BloquesValidacion).Z;
            string error = z >= ZCertificacion ? EscritorPesos.Escribir(Path.Combine(_dirAgents, ag.Archivo), ag, ea.Campeon, _rangos[ag.Nombre]) : null;
            if (z >= ZCertificacion) resultado = error == null ? $"campeon escrito en {ag.Archivo}" : "NO escrito: " + error;
            resultado += $" (z={z:F2})";
        }
        ea.Certificado = true;
        Console.WriteLine($"Certificacion {ag.Nombre}: {resultado}");
    }

    private static string EncontrarSdk()
    {
        foreach (var inicio in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (string dir = inicio; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                foreach (var sdk in new[] { dir, Path.Combine(dir, "FI"), Path.Combine(dir, "Fi") })
                    if (File.Exists(Path.Combine(sdk, "Agents", "FI.cs"))) return sdk;
        throw new DirectoryNotFoundException("No se encontro Agents/FI.cs.");
    }
}
