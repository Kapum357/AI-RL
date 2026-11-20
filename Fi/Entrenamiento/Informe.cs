using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

/// <summary>Historial por ciclo (CSV) y resumen final en Markdown, por agente entrenado, en Entrenamiento/resultados/.</summary>
public static class Informe
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void EscribirHistorialCsv(EstadoEntrenamiento e, string dir)
    {
        var sb = new StringBuilder("Agente,Ciclo,Minutos,FitnessEntreno,PasoMedio,PasoMax,MesasPorLineup,DiffVsCampeon,ZVsCampeon,DiffVsBaseline,ZVsBaseline,Promovido,Estado\n");
        foreach (var a in e.Agentes)
            foreach (var r in a.Historial)
                sb.AppendLine(string.Join(",", a.Nombre, r.Ciclo, F(r.Minutos, 1), F(r.FitnessEntreno, 4), F(r.PasoMedio, 4), F(r.PasoMax, 4), r.MesasPorLineup,
                    F(r.VsCampeon.DiffMedia * 100, 2), F(r.VsCampeon.Z, 2), F(r.VsBaseline.DiffMedia * 100, 2), F(r.VsBaseline.Z, 2),
                    r.Promovido ? "si" : "no", "\"" + r.Estado + "\""));
        EscrituraSegura.Escribir(Path.Combine(dir, "historial.csv"), sb.ToString(), new UTF8Encoding(true), conCopia: false);
    }

    public static void Escribir(EstadoEntrenamiento e, IReadOnlyList<AgenteEntrenable> agentes, IReadOnlyDictionary<string, IRangosAgente> rangos, string dir)
    {
        EscribirHistorialCsv(e, dir);
        string resumen = Resumen(e, agentes, rangos);
        EscrituraSegura.Escribir(Path.Combine(dir, "resumen_final.md"), resumen, new UTF8Encoding(false), conCopia: false);
        Console.WriteLine("\n" + resumen);
        Console.WriteLine($"\nResumen: {Path.Combine(dir, "resumen_final.md")}");
    }

    private static string Resumen(EstadoEntrenamiento e, IReadOnlyList<AgenteEntrenable> agentes, IReadOnlyDictionary<string, IRangosAgente> rangos)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Resumen final — Entrenamiento unificado");
        sb.AppendLine();
        sb.AppendLine($"- Generado: {DateTime.Now:yyyy-MM-dd HH:mm} | Modo: **{e.Modo}** | Agentes entrenados: {string.Join(", ", agentes.Select(a => a.Nombre))} | jackpot: **congelado**");
        sb.AppendLine($"- Motivo de parada (gobernado solo por FI): **{e.MotivoParada ?? "sin parar (pausa)"}**");
        sb.AppendLine($"- Ciclos: {e.Ciclo} | Tiempo total: {F(e.MinutosTotales / 60.0, 2)} h");
        sb.AppendLine();
        sb.AppendLine("## Configuración");
        sb.AppendLine();
        sb.AppendLine("- Optimizador: sep-CMA-ES (covarianza diagonal) por agente, en [0,1]^n con reparación a los rangos lógicos. Todos los candidatos de una generación juegan las mismas mesas (números aleatorios comunes). Mesas de 30 manos, stack 10 000, top 3 clasifica.");
        sb.AppendLine($"- Jefe Final **Archimago**: {(Arena.ConArchimago ? $"incluido como rival FIJO y CONGELADO (caja negra cargada desde Assembly-CSharp.dll; jamás se modifica ni se entrena) en {Arena.ShareArchimagoEntreno * 100:F0}% de los lineups de entrenamiento y en la validación/certificación. Las mesas con Archimago se juegan con reglas de MESA FINAL (solo clasifica el 1.º; los agentes ven IsFinalTable = true), por lo que ahí Clasif% = Gana%." : "**NO incluido** (--sin-archimago: degradación explícita; este resultado no mide la mesa final real).")}");
        sb.AppendLine("- Rivales de entrenamiento (peso de muestreo; 25% de mesas de 4-5 jugadores, Archimago nunca se recorta; FI_base fijo, FI_camp y PokerDaemon_camp solo cambian al promover): " + string.Join("; ", Arena.LineupsEntreno.Select(l => $"{l.Nombre}{(l.Final ? " [final]" : "")} ×{l.Peso:0.#}")) + ".");
        sb.AppendLine("- Rivales de validación: " + string.Join("; ", Arena.LineupsValidacion.Select(l => l.Nombre + (l.Final ? " [final]" : ""))) + ". MiAgente, Rival, jackpot_v0 y FI_degradado nunca aparecen al entrenar.");
        sb.AppendLine("- Promoción: z ≥ 2 pareado vs campeón (z ≥ 2.3 si se amplió de 150 a 600 mesas/lineup) y ningún lineup peor que el baseline en más de 2 SE. Parada de FI: 4 ciclos sin promoción, paso CMA < 0.02 o z ≤ −2 dos ciclos seguidos (rollback). El agente secundario usa los mismos criterios pero solo se congela localmente.");
        sb.AppendLine("- Certificación: reloj real y semillas nunca usadas; solo se escribe `Agents/<Agente>.cs` si el campeón vence al baseline con z ≥ 1.0 y pasa `Validar()`.");
        sb.AppendLine();

        foreach (var ag in agentes)
        {
            var ea = e.Agente(ag.Nombre);
            if (ea == null) continue;
            var r = rangos[ag.Nombre];
            double[] final = ea.Cert != null && ea.Cert.Elegido == "campeon" ? ea.Campeon : r.Baseline;
            sb.AppendLine($"## {ag.Nombre}");
            sb.AppendLine();
            sb.AppendLine($"- Parámetros entrenables: {r.N} | invariantes de orden: {r.Invariantes} | congelados: {Protegidos.Describir(ag.Archivo)}");
            sb.AppendLine($"- Generaciones: {ea.Cma.Generacion} (λ = {ea.Cma.Lambda}, {ea.MesasPorCandidato} mesas por candidato, {ea.GensPorCiclo} por ciclo) | Promociones: {ea.Promociones} (último en el ciclo {ea.CicloCampeon})");
            if (ea.CongeladoLocal) sb.AppendLine($"- Congelado localmente: {ea.MotivoCongelado}");
            sb.AppendLine($"- Versión final: **{ea.Cert?.Elegido ?? "sin certificar"}** — {ea.Cert?.Nota}");
            sb.AppendLine();
            sb.AppendLine("| Ciclo | Horas | Fitness | Mesas/lineup | Δ vs campeón | z | Δ vs baseline | z | Estado |");
            sb.AppendLine("|---:|---:|---:|---:|---:|---:|---:|---:|---|");
            foreach (var h in ea.Historial)
                sb.AppendLine($"| {h.Ciclo} | {F(h.Minutos / 60, 2)} | {F(h.FitnessEntreno, 3)} | {h.MesasPorLineup} | {Entrenador.Pct(h.VsCampeon.DiffMedia)} | {F(h.VsCampeon.Z, 2)} | {Entrenador.Pct(h.VsBaseline.DiffMedia)} | {F(h.VsBaseline.Z, 2)} | {h.Estado} |");
            sb.AppendLine();

            var p = ea.Cert?.CampeonVsBaseline;
            if (p != null)
            {
                sb.AppendLine($"### Certificación ({ea.Cert.MesasPorLineup} mesas por lineup, reloj real)");
                sb.AppendLine();
                TablaPareada(sb, p, "campeón", "baseline");
            }
            else if (ea.Historial.Count > 0)
            {
                sb.AppendLine("### Última validación (sin certificación: ningún candidato superó al baseline; se muestra el candidato CMA-ES vs el baseline)");
                sb.AppendLine();
                TablaPareada(sb, ea.Historial[ea.Historial.Count - 1].VsBaseline, "candidato", "baseline");
            }

            sb.AppendLine("### Parámetros que más cambiaron (relativo al ancho de su rango)");
            sb.AppendLine();
            sb.AppendLine("| Índice | Parámetro | Rango | Baseline | Final | Cambio / ancho |");
            sb.AppendLine("|---:|---|---|---:|---:|---:|");
            foreach (int i in Enumerable.Range(0, r.N).OrderByDescending(i => Cambio(r, final, i)).Take(15))
                sb.AppendLine($"| {i} | {r.Nombre(i)} | [{F(r.Min[i], 2)}, {F(r.Max[i], 2)}] | {F(r.Baseline[i], 3)} | {F(final[i], 3)} | {F(Cambio(r, final, i) * 100, 1)}% |");
            var errores = r.Validar(final, 1e-6);
            sb.AppendLine();
            sb.AppendLine(errores.Count == 0 ? "Validación de rangos del vector final: **OK**." : $"Validación de rangos: {errores.Count} problemas — {errores[0]}");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>Tabla por lineup con Clasif% (regla de la mesa), Gana% (1.º) y Top3%, y la linea de la mesa final contra Archimago.</summary>
    private static void TablaPareada(StringBuilder sb, Pareada p, string a, string b)
    {
        bool extra = p.GanaA.Count == p.Lineups.Count && p.Top3A.Count == p.Lineups.Count;
        sb.AppendLine($"| Lineup | Clasif% {a} | Clasif% {b} | Diferencia | SE | Gana% {a} | Gana% {b} | Top3% {a} | Top3% {b} |");
        sb.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|");
        for (int l = 0; l < p.Lineups.Count; l++)
        {
            bool fin = l < p.EsFinal.Count && p.EsFinal[l];
            string e1 = extra ? $"{F(p.GanaA[l] * 100, 1)}% | {F(p.GanaB[l] * 100, 1)}% | {F(p.Top3A[l] * 100, 1)}% | {F(p.Top3B[l] * 100, 1)}%" : "- | - | - | -";
            sb.AppendLine($"| {p.Lineups[l]}{(fin ? " **[mesa final: Clasif% = Gana%]**" : "")} | {F(p.ClasifA[l] * 100, 1)}% | {F(p.ClasifB[l] * 100, 1)}% | {Entrenador.Pct(p.Diff[l])} | {F(p.SE[l] * 100, 1)} | {e1} |");
        }
        sb.AppendLine($"| **Media** | {F(p.ClasifA.Average() * 100, 1)}% | {F(p.ClasifB.Average() * 100, 1)}% | **{Entrenador.Pct(p.DiffMedia)}** | {F(p.SEMedia * 100, 1)} (z = {F(p.Z, 2)}) | | | | |");
        sb.AppendLine();
        for (int l = 0; extra && l < p.Lineups.Count; l++)
        {
            if (!(l < p.EsFinal.Count && p.EsFinal[l]) || !p.Lineups[l].Contains(Arena.Boss)) continue;
            sb.AppendLine($"**Mesa final contra Archimago** ({p.Mesas[l]} mesas): Gana% (1.er puesto) {a} **{F(p.GanaA[l] * 100, 1)}%** vs {b} {F(p.GanaB[l] * 100, 1)}% " +
                          $"(base de azar 1/6 = 16.7%) | Top-3 {F(p.Top3A[l] * 100, 1)}% vs {F(p.Top3B[l] * 100, 1)}% | diferencia de Gana% {Entrenador.Pct(p.Diff[l])} ± {F(p.SE[l] * 100, 1)} (1 SE).");
            sb.AppendLine();
        }
    }

    private static double Cambio(IRangosAgente r, double[] final, int i) => Math.Abs(final[i] - r.Baseline[i]) / Math.Max(1e-9, r.Max[i] - r.Min[i]);

    private static string F(double v, int dec) => v.ToString("F" + dec, Inv);
}
