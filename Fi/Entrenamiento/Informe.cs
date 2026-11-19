using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

/// <summary>Historial por ciclo, resumen final en Markdown y prompt para Claude en Word.</summary>
public static class Informe
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void EscribirHistorialCsv(EstadoV2 e, string dirV2)
    {
        var sb = new StringBuilder("Ciclo,Minutos,FitnessEntreno,PasoMedio,PasoMax,MesasPorLineup,DiffVsCampeon,ZVsCampeon,DiffVsBaseline,ZVsBaseline,Promovido,Estado\n");
        foreach (var r in e.Historial)
            sb.AppendLine(string.Join(",", r.Ciclo, F(r.Minutos, 1), F(r.FitnessEntreno, 4), F(r.PasoMedio, 4), F(r.PasoMax, 4), r.MesasPorLineup,
                F(r.VsCampeon.DiffMedia * 100, 2), F(r.VsCampeon.Z, 2), F(r.VsBaseline.DiffMedia * 100, 2), F(r.VsBaseline.Z, 2),
                r.Promovido ? "si" : "no", "\"" + r.Estado + "\""));
        File.WriteAllText(Path.Combine(dirV2, "historial.csv"), sb.ToString(), Encoding.UTF8);
    }

    public static void Escribir(EstadoV2 e, Rangos rangos, string dirV2)
    {
        EscribirHistorialCsv(e, dirV2);
        string resumen = Resumen(e, rangos, dirV2);
        File.WriteAllText(Path.Combine(dirV2, "resumen_final.md"), resumen, Encoding.UTF8);
        File.WriteAllText(Path.Combine(dirV2, "prompt_claude_word.md"), Prompt(resumen), Encoding.UTF8);
        Console.WriteLine("\n" + resumen);
        Console.WriteLine($"\nResumen: {Path.Combine(dirV2, "resumen_final.md")}");
        Console.WriteLine($"Prompt para Claude en Word: {Path.Combine(dirV2, "prompt_claude_word.md")}");
    }

    private static string Resumen(EstadoV2 e, Rangos rangos, string dirV2)
    {
        var sb = new StringBuilder();
        double[] final = e.Cert != null && e.Cert.Elegido == "campeon" ? e.Campeon : rangos.Baseline;
        int generaciones = e.Cma.Generacion;

        sb.AppendLine("# Resumen final — Entrenamiento FI v2");
        sb.AppendLine();
        sb.AppendLine($"- Generado: {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"- Motivo de parada: **{e.MotivoParada}**");
        sb.AppendLine($"- Ciclos completados: {e.Historial.Count} | Generaciones CMA-ES: {generaciones} | Tiempo total: {F(e.MinutosTotales / 60.0, 2)} h");
        sb.AppendLine($"- Promociones de campeón: {e.Promociones} (último en el ciclo {e.CicloCampeon})");
        sb.AppendLine($"- Versión final escrita en Agents/FI.cs: **{(e.Cert?.Elegido == "campeon" ? "campeón entrenado" : "baseline (FI hecho a mano, pesos de b718a6b)")}**");
        sb.AppendLine();
        sb.AppendLine("## Configuración");
        sb.AppendLine();
        sb.AppendLine($"- Optimizador: sep-CMA-ES (covarianza diagonal) sobre los {Rangos.N} parámetros, λ = {e.Cma.Lambda}, {e.MesasPorCandidato} mesas por candidato y generación, {e.GensPorCiclo} generaciones por ciclo.");
        sb.AppendLine("- Todos los candidatos de una generación juegan las mismas mesas (números aleatorios comunes). Mesas de 30 manos, stack 10 000, top 3 clasifica.");
        sb.AppendLine("- Sin red neuronal: la MLP 16→12→3 (243 de los 427 parámetros originales, el 57 %) se eliminó. Solo aportaba un empujón pequeño a la decisión postflop y hacía el espacio de búsqueda demasiado grande para converger en una noche.");
        sb.AppendLine($"- Rangos: {Rangos.N} parámetros. Preflop en [0,1] y a ±{F(Rangos.DeltaPreflop, 2)} del valor hecho a mano, con orden de manos obligatorio ({rangos.AristasOrden} relaciones); 13 umbrales tácticos con rango propio (tabla abajo).");
        sb.AppendLine("- Rivales de entrenamiento: " + string.Join("; ", Arena.LineupsEntreno.Select(l => l.Nombre)) + " (25% de las mesas con 4-5 jugadores; las mesas con FI_base/FI_camp son autojuego: FI_base es el FI original, siempre fijo, y FI_camp el campeón actual, que solo cambia al promover).");
        sb.AppendLine("- Rivales de validación: " + string.Join("; ", Arena.LineupsValidacion.Select(l => l.Nombre)) + ". MiAgente, Rival, jackpot viejo y FI degradado nunca aparecen en el entrenamiento.");
        sb.AppendLine("- Promoción: mejora pareada vs campeón con z ≥ 2 y ningún lineup de validación peor que el baseline en más de 2 errores estándar. Parada: 4 ciclos sin promoción, paso del optimizador < 0.02, o validación peor que el campeón (z ≤ −2) dos ciclos seguidos.");
        sb.AppendLine();

        sb.AppendLine("## Evolución por ciclo (validación pareada, semillas nuevas en cada ciclo)");
        sb.AppendLine();
        sb.AppendLine("| Ciclo | Horas | Fitness entreno | Mesas/lineup | Δ vs campeón | z | Δ vs baseline | z | Estado |");
        sb.AppendLine("|---:|---:|---:|---:|---:|---:|---:|---:|---|");
        foreach (var r in e.Historial)
            sb.AppendLine($"| {r.Ciclo} | {F(r.Minutos / 60, 2)} | {F(r.FitnessEntreno, 3)} | {r.MesasPorLineup} | {EntrenadorV2.Pct(r.VsCampeon.DiffMedia)} | {F(r.VsCampeon.Z, 2)} | {EntrenadorV2.Pct(r.VsBaseline.DiffMedia)} | {F(r.VsBaseline.Z, 2)} | {r.Estado} |");
        sb.AppendLine();

        if (e.Cert?.CampeonVsBaseline != null)
        {
            var p = e.Cert.CampeonVsBaseline;
            sb.AppendLine($"## Certificación final (FI con reloj real de 175 ms, {e.Cert.MesasPorLineup} mesas por lineup, semillas nunca usadas)");
            sb.AppendLine();
            sb.AppendLine("| Lineup | Clasif% campeón | Clasif% baseline | Diferencia | Error estándar |");
            sb.AppendLine("|---|---:|---:|---:|---:|");
            for (int l = 0; l < p.Lineups.Count; l++)
                sb.AppendLine($"| {p.Lineups[l]} | {F(p.ClasifA[l] * 100, 1)}% | {F(p.ClasifB[l] * 100, 1)}% | {EntrenadorV2.Pct(p.Diff[l])} | {F(p.SE[l] * 100, 1)} |");
            sb.AppendLine($"| **Media** | {F(p.ClasifA.Average() * 100, 1)}% | {F(p.ClasifB.Average() * 100, 1)}% | **{EntrenadorV2.Pct(p.DiffMedia)}** | {F(p.SEMedia * 100, 1)} (z = {F(p.Z, 2)}) |");
            sb.AppendLine();
            sb.AppendLine($"Decisión: se queda el **{e.Cert.Elegido}** (regla: campeón solo si le gana al baseline con z ≥ 1.0 en semillas nunca usadas; ante la duda se queda el baseline).");
        }
        else
        {
            sb.AppendLine("## Certificación final");
            sb.AppendLine();
            sb.AppendLine("Ningún candidato superó al baseline de forma significativa, así que se mantiene el FI hecho a mano sin certificación adicional.");
        }
        sb.AppendLine();

        string ablacion = Path.Combine(dirV2, "ablacion_mlp.csv");
        if (File.Exists(ablacion))
        {
            sb.AppendLine("## Ablación: FI con y sin red neuronal (mismos pesos hechos a mano; Clasif%, 600 mesas por lineup)");
            sb.AppendLine();
            var filas = File.ReadAllLines(ablacion).Where(l => l.Trim().Length > 0).ToArray();
            sb.AppendLine("| " + string.Join(" | ", filas[0].Split(',')) + " |");
            sb.AppendLine("|" + string.Concat(Enumerable.Repeat("---|", filas[0].Split(',').Length)));
            foreach (var l in filas.Skip(1)) sb.AppendLine("| " + string.Join(" | ", l.Split(',')) + " |");
            sb.AppendLine();
        }

        sb.AppendLine("## Umbrales tácticos (baseline → final)");
        sb.AppendLine();
        sb.AppendLine("| Índice | Parámetro | Rango permitido | Baseline | Final |");
        sb.AppendLine("|---:|---|---|---:|---:|");
        for (int k = 0; k < Rangos.Escalares.Length; k++)
        {
            int i = Rangos.OffsetEscalares + k;
            sb.AppendLine($"| {i} | {Rangos.Escalares[k].Nombre} | [{F(rangos.Min[i], 2)}, {F(rangos.Max[i], 2)}] | {F(rangos.Baseline[i], 3)} | {F(final[i], 3)} |");
        }
        sb.AppendLine();

        sb.AppendLine("## Parámetros que más cambiaron (relativo al ancho de su rango)");
        sb.AppendLine();
        sb.AppendLine("| Índice | Parámetro | Baseline | Final | Cambio / ancho |");
        sb.AppendLine("|---:|---|---:|---:|---:|");
        foreach (int i in Enumerable.Range(0, Rangos.N)
                     .OrderByDescending(i => Math.Abs(final[i] - rangos.Baseline[i]) / Math.Max(1e-9, rangos.Max[i] - rangos.Min[i])).Take(15))
            sb.AppendLine($"| {i} | {Rangos.Nombre(i)} | {F(rangos.Baseline[i], 3)} | {F(final[i], 3)} | {F(Math.Abs(final[i] - rangos.Baseline[i]) / Math.Max(1e-9, rangos.Max[i] - rangos.Min[i]) * 100, 1)}% |");
        var errores = rangos.Validar(final, 1e-6);
        sb.AppendLine();
        sb.AppendLine(errores.Count == 0 ? "Validación de rangos del vector final: **OK** (todos los parámetros dentro de rango y orden preflop respetado)." : $"Validación de rangos: {errores.Count} problemas — {errores[0]}");
        sb.AppendLine();

        string cribado = Path.Combine(dirV2, "cribado_versiones.csv");
        if (File.Exists(cribado))
        {
            sb.AppendLine("## Diagnóstico previo: las 22 versiones históricas de FI (Clasif%, cribado de 200-300 mesas por lineup)");
            sb.AppendLine();
            var lineas = File.ReadAllLines(cribado).Where(l => l.Trim().Length > 0).ToArray();
            sb.AppendLine("| " + string.Join(" | ", lineas[0].Split(',')) + " |");
            sb.AppendLine("|" + string.Concat(Enumerable.Repeat("---|", lineas[0].Split(',').Length)));
            foreach (var l in lineas.Skip(1)) sb.AppendLine("| " + string.Join(" | ", l.Split(',')) + " |");
            sb.AppendLine();
            sb.AppendLine("A–D son lineups con agentes integrados y del repo; E_Train es el ecosistema del entrenamiento viejo (jackpot×3 + Random×2). Las versiones entrenadas con el pipeline viejo solo ganan en E_Train: es la firma del sobreajuste.");
        }
        return sb.ToString();
    }

    private static string Prompt(string resumen)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Eres mi asistente de edición en Word. Tengo abierto el informe «Proyecto Final Fundamentos — FI: agente autónomo híbrido para Limit Texas Hold'em 6-Max» (Documento_final_FI.docx). Debes ACTUALIZAR SU CONTENIDO con los resultados del entrenamiento final que pego al final de este mensaje. El informe ya existe y está bien estructurado: edítalo, no lo rehagas.");
        sb.AppendLine();
        sb.AppendLine("REGLAS ESTRICTAS");
        sb.AppendLine("1. NO cambies la estructura. Conserva exactamente los mismos títulos y subtítulos con su numeración (1. Resumen; 2. Introducción 2.1–2.3; 3. Objetivos 3.1–3.2; 4. Marco teórico 4.1–4.7; 5. Metodología 5.1–5.5; 6. Resultados; 7. Discusión y análisis; 8. Conclusiones; Referencias), el orden de las secciones, los pies de figura y de tabla («Figura 1/2/3», «Tabla 1/2/3»), las ecuaciones numeradas (1)–(4), el estilo, las fuentes y los márgenes. No agregues ni quites secciones ni subtítulos. Solo cambia el texto, las celdas de tablas y los datos de las figuras que describen lo que cambió.");
        sb.AppendLine("2. El documento completo debe quedar en MENOS DE 5 PÁGINAS (incluyendo tablas, figuras y referencias). Al terminar, verifica el número de páginas; si pasa de 4.9, recorta: resume párrafos largos, une frases, elimina repeticiones entre secciones (Resumen, Discusión y Conclusiones no deben repetir los mismos números), reduce filas de la Tabla 3 a las del agente FI y a un solo rival de referencia, y baja el tamaño de las figuras. Recorta texto antes que datos; nunca borres un título.");
        sb.AppendLine("3. Usa los números EXACTAMENTE como aparecen en el resumen de abajo. No los recalcules, no los redondees distinto y no inventes datos. Si una afirmación necesita un dato que no está, déjalo como comentario de Word en vez de suponerlo. Si la diferencia entre dos versiones tiene |z| < 2, escribe que no es concluyente.");
        sb.AppendLine("4. Activa el control de cambios y deja un comentario corto en cada sección que modifiques explicando qué cambió, para que yo lo revise. No toques lo que no esté en la lista de abajo.");
        sb.AppendLine("5. Escribe en español, con el mismo registro académico y la misma voz del informe.");
        sb.AppendLine();
        sb.AppendLine("QUÉ CAMBIÓ EN EL PROYECTO (explícalo, de forma breve, dentro de las secciones existentes)");
        sb.AppendLine("- El entrenamiento anterior (co-evolución FI vs jackpot con estrategias evolutivas + Adam sobre 427 parámetros, ejecutado con entrenar-auto.ps1) sobreajustó. El diagnóstico se hizo comparando 22 versiones históricas de FI en mesas con agentes integrados y del repositorio: las versiones entrenadas solo ganaban en el ecosistema donde se entrenaron (jackpot×3 + Random×2) y perdían frente a los pesos hechos a mano en los demás. Causas: (a) rivales endogámicos, solo FI, jackpot y un poco de Random; (b) filtro de promoción con ~10 % de falsos positivos aplicado miles de veces, que aceptó ruido; (c) validación con la misma semilla; (d) parámetros sin límites, que dejaron la tabla preflop y los umbrales sin sentido (AA quedó como mano media, el umbral de apertura permitía abrir casi todo).");
        sb.AppendLine("- Se ELIMINÓ la red neuronal MLP 16→12→3 de FI. Eran 243 de los 427 parámetros (57 %), solo aportaba un empujón pequeño (pesos θ₉ y θ₁₀ de 0.06 y 0.05) a la decisión postflop y hacía el espacio de búsqueda demasiado grande para converger en una noche. Ahora FI tiene 182 parámetros interpretables: 169 fuerzas preflop + 13 umbrales tácticos (antes 15: desaparecen los dos pesos de la MLP). La tabla de ablación del resumen compara FI con y sin la red.");
        sb.AppendLine("- Nuevo entrenamiento (reemplaza a entrenar-auto.ps1): sep-CMA-ES sobre los 182 parámetros, cada uno con un rango con sentido y con orden obligatorio en la tabla preflop; todos los candidatos juegan las mismas mesas; rival fijo jackpot más agentes integrados (Heuristic, Station, Raiser, Random) y autojuego controlado contra el FI original (siempre fijo) y el campeón actual (que solo cambia al promover tras validar); validación pareada con semillas nuevas en cada ciclo contra rivales que nunca se ven al entrenar (MiAgente, Rival, un jackpot viejo, un FI degradado); promoción solo si la mejora es significativa y ningún lineup empeora; parada por convergencia (meseta, parámetros quietos o sobreajuste) y no por tiempo; certificación final con el reloj real. Corrió en un GitHub Codespace con el script entrenar-noche.sh.");
        sb.AppendLine();
        sb.AppendLine("QUÉ EDITAR EN CADA SECCIÓN (solo contenido, mismos títulos)");
        sb.AppendLine("- 1. Resumen: reemplaza el párrafo de la sesión de entrenamiento y los números por los del resumen final (versión elegida, motivo de parada, resultado de la certificación). Máximo 2 párrafos cortos.");
        sb.AppendLine("- 3.2 Objetivos específicos: en el objetivo que habla de ajustar los 427 parámetros por co-evolución, di que son 182 parámetros acotados, sin red neuronal, ajustados con validación pareada y parada por convergencia. Ajusta también el objetivo de medición si menciona la validación por ciclo.");
        sb.AppendLine("- 4.7 «Red de valor, co-evolución y sobreajuste»: conserva el título tal cual, pero cambia el contenido: la MLP existió pero se retiró y por qué; qué es el sobreajuste en co-evolución (rivales endogámicos, ruido aceptado como mejora, parámetros sin límites) y en qué consiste el remedio (rangos, validación con rivales no vistos, parada por convergencia).");
        sb.AppendLine("- 5.3 Diseño del agente: en el texto y en la Tabla 1 quita la red de valor del flujo de decisión. En la fila «Fuerza preflop» cambia «quince umbrales tácticos θ₀…θ₁₄» por «trece umbrales tácticos θ₀…θ₁₂». En la fila «Quietud y red de valor» conserva el nombre de la fila pero describe solo la quietud (pot odds con costo de re-subidas) y aclara que ya no hay MLP. En la fila «Acción postflop» reindexa los umbrales: bluff-catch θ₉ y θ₁₀, implied odds θ₁₁ y θ₁₂, y quita los empujones de la MLP. Si la Figura 1 incluye la caja de la MLP, déjala marcada como «retirada» en el pie de figura en vez de rehacer la figura.");
        sb.AppendLine("- 5.4 Instrumentos de medición y 5.5 Procedimiento: reemplaza entrenar-auto.ps1 por el nuevo entrenamiento (EntrenadorV2 ejecutado con entrenar-noche.sh en un Codespace) y sus instrumentos (validación pareada por ciclo, ablación con y sin MLP, certificación final). Actualiza los criterios de decisión: promoción con z ≥ 2, parada por meseta de 4 ciclos, por paso del optimizador < 0.02 o por sobreajuste.");
        sb.AppendLine("- 6. Resultados: reemplaza el contenido por los resultados del resumen. La Tabla 2 (convergencia por ciclo) pasa a ser la evolución por ciclo del nuevo entrenamiento; la Tabla 3 (certificación final) pasa a ser la certificación campeón vs baseline por lineup. Mantén los números de tabla y figura. Si la Figura 2 o la 3 muestran datos viejos, déjalas con un comentario pidiéndome regenerarlas (no las inventes), y deja el pie de figura describiendo los datos nuevos. Incluye en una o dos líneas la ablación con y sin MLP y el diagnóstico de las 22 versiones.");
        sb.AppendLine("- 7. Discusión y análisis: reevalúa las hipótesis (H1, etc.) con los datos nuevos, conservando su formato. Interpreta la ablación (¿la red aportaba algo?) y la certificación con sus errores estándar. Menciona como limitación que la validación usa mesas simuladas y no los agentes reales de otros estudiantes.");
        sb.AppendLine("- 8. Conclusiones: actualiza el grado de cumplimiento del objetivo general y los específicos según los resultados, e indica la versión final de FI y su decisión (campeón o baseline) con su respaldo estadístico.");
        sb.AppendLine("- 2. Introducción, 4.1–4.6, Referencias: no los cambies salvo que contengan una afirmación que ahora sea falsa (por ejemplo, que FI usa una red neuronal); en ese caso corrige solo esa frase.");
        sb.AppendLine();
        sb.AppendLine("Cuando termines, responde con una lista de 5 líneas: qué secciones cambiaste, el número final de páginas y cualquier dato que no pudiste completar.");
        sb.AppendLine();
        sb.AppendLine("RESUMEN DEL ENTRENAMIENTO (salida final del script; es la única fuente de datos permitida)");
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine(resumen);
        sb.AppendLine("---");
        return sb.ToString();
    }

    private static string F(double v, int dec) => v.ToString("F" + dec, Inv);
}
