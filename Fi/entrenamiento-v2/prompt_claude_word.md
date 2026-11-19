Eres mi asistente de edición en Word. Tengo abierto el informe «Proyecto Final Fundamentos — FI: agente autónomo híbrido para Limit Texas Hold'em 6-Max» (Documento_final_FI.docx). Debes ACTUALIZAR SU CONTENIDO con los resultados del entrenamiento final que pego al final de este mensaje. El informe ya existe y está bien estructurado: edítalo, no lo rehagas.

REGLAS ESTRICTAS
1. NO cambies la estructura. Conserva exactamente los mismos títulos y subtítulos con su numeración (1. Resumen; 2. Introducción 2.1–2.3; 3. Objetivos 3.1–3.2; 4. Marco teórico 4.1–4.7; 5. Metodología 5.1–5.5; 6. Resultados; 7. Discusión y análisis; 8. Conclusiones; Referencias), el orden de las secciones, los pies de figura y de tabla («Figura 1/2/3», «Tabla 1/2/3»), las ecuaciones numeradas (1)–(4), el estilo, las fuentes y los márgenes. No agregues ni quites secciones ni subtítulos. Solo cambia el texto, las celdas de tablas y los datos de las figuras que describen lo que cambió.
2. El documento completo debe quedar en MENOS DE 5 PÁGINAS (incluyendo tablas, figuras y referencias). Al terminar, verifica el número de páginas; si pasa de 4.9, recorta: resume párrafos largos, une frases, elimina repeticiones entre secciones (Resumen, Discusión y Conclusiones no deben repetir los mismos números), reduce filas de la Tabla 3 a las del agente FI y a un solo rival de referencia, y baja el tamaño de las figuras. Recorta texto antes que datos; nunca borres un título.
3. Usa los números EXACTAMENTE como aparecen en el resumen de abajo. No los recalcules, no los redondees distinto y no inventes datos. Si una afirmación necesita un dato que no está, déjalo como comentario de Word en vez de suponerlo. Si la diferencia entre dos versiones tiene |z| < 2, escribe que no es concluyente.
4. Activa el control de cambios y deja un comentario corto en cada sección que modifiques explicando qué cambió, para que yo lo revise. No toques lo que no esté en la lista de abajo.
5. Escribe en español, con el mismo registro académico y la misma voz del informe.

QUÉ CAMBIÓ EN EL PROYECTO (explícalo, de forma breve, dentro de las secciones existentes)
- El entrenamiento anterior (co-evolución FI vs jackpot con estrategias evolutivas + Adam sobre 427 parámetros, ejecutado con entrenar-auto.ps1) sobreajustó. El diagnóstico se hizo comparando 22 versiones históricas de FI en mesas con agentes integrados y del repositorio: las versiones entrenadas solo ganaban en el ecosistema donde se entrenaron (jackpot×3 + Random×2) y perdían frente a los pesos hechos a mano en los demás. Causas: (a) rivales endogámicos, solo FI, jackpot y un poco de Random; (b) filtro de promoción con ~10 % de falsos positivos aplicado miles de veces, que aceptó ruido; (c) validación con la misma semilla; (d) parámetros sin límites, que dejaron la tabla preflop y los umbrales sin sentido (AA quedó como mano media, el umbral de apertura permitía abrir casi todo).
- Se ELIMINÓ la red neuronal MLP 16→12→3 de FI. Eran 243 de los 427 parámetros (57 %), solo aportaba un empujón pequeño (pesos θ₉ y θ₁₀ de 0.06 y 0.05) a la decisión postflop y hacía el espacio de búsqueda demasiado grande para converger en una noche. Ahora FI tiene 182 parámetros interpretables: 169 fuerzas preflop + 13 umbrales tácticos (antes 15: desaparecen los dos pesos de la MLP). La tabla de ablación del resumen compara FI con y sin la red.
- Nuevo entrenamiento (reemplaza a entrenar-auto.ps1): sep-CMA-ES sobre los 182 parámetros, cada uno con un rango con sentido y con orden obligatorio en la tabla preflop; todos los candidatos juegan las mismas mesas; rival fijo jackpot más agentes integrados (Heuristic, Station, Raiser, Random) y autojuego controlado contra el FI original (siempre fijo) y el campeón actual (que solo cambia al promover tras validar); validación pareada con semillas nuevas en cada ciclo contra rivales que nunca se ven al entrenar (MiAgente, Rival, un jackpot viejo, un FI degradado); promoción solo si la mejora es significativa y ningún lineup empeora; parada por convergencia (meseta, parámetros quietos o sobreajuste) y no por tiempo; certificación final con el reloj real. Corrió en un GitHub Codespace con el script entrenar-noche.sh.

QUÉ EDITAR EN CADA SECCIÓN (solo contenido, mismos títulos)
- 1. Resumen: reemplaza el párrafo de la sesión de entrenamiento y los números por los del resumen final (versión elegida, motivo de parada, resultado de la certificación). Máximo 2 párrafos cortos.
- 3.2 Objetivos específicos: en el objetivo que habla de ajustar los 427 parámetros por co-evolución, di que son 182 parámetros acotados, sin red neuronal, ajustados con validación pareada y parada por convergencia. Ajusta también el objetivo de medición si menciona la validación por ciclo.
- 4.7 «Red de valor, co-evolución y sobreajuste»: conserva el título tal cual, pero cambia el contenido: la MLP existió pero se retiró y por qué; qué es el sobreajuste en co-evolución (rivales endogámicos, ruido aceptado como mejora, parámetros sin límites) y en qué consiste el remedio (rangos, validación con rivales no vistos, parada por convergencia).
- 5.3 Diseño del agente: en el texto y en la Tabla 1 quita la red de valor del flujo de decisión. En la fila «Fuerza preflop» cambia «quince umbrales tácticos θ₀…θ₁₄» por «trece umbrales tácticos θ₀…θ₁₂». En la fila «Quietud y red de valor» conserva el nombre de la fila pero describe solo la quietud (pot odds con costo de re-subidas) y aclara que ya no hay MLP. En la fila «Acción postflop» reindexa los umbrales: bluff-catch θ₉ y θ₁₀, implied odds θ₁₁ y θ₁₂, y quita los empujones de la MLP. Si la Figura 1 incluye la caja de la MLP, déjala marcada como «retirada» en el pie de figura en vez de rehacer la figura.
- 5.4 Instrumentos de medición y 5.5 Procedimiento: reemplaza entrenar-auto.ps1 por el nuevo entrenamiento (EntrenadorV2 ejecutado con entrenar-noche.sh en un Codespace) y sus instrumentos (validación pareada por ciclo, ablación con y sin MLP, certificación final). Actualiza los criterios de decisión: promoción con z ≥ 2, parada por meseta de 4 ciclos, por paso del optimizador < 0.02 o por sobreajuste.
- 6. Resultados: reemplaza el contenido por los resultados del resumen. La Tabla 2 (convergencia por ciclo) pasa a ser la evolución por ciclo del nuevo entrenamiento; la Tabla 3 (certificación final) pasa a ser la certificación campeón vs baseline por lineup. Mantén los números de tabla y figura. Si la Figura 2 o la 3 muestran datos viejos, déjalas con un comentario pidiéndome regenerarlas (no las inventes), y deja el pie de figura describiendo los datos nuevos. Incluye en una o dos líneas la ablación con y sin MLP y el diagnóstico de las 22 versiones.
- 7. Discusión y análisis: reevalúa las hipótesis (H1, etc.) con los datos nuevos, conservando su formato. Interpreta la ablación (¿la red aportaba algo?) y la certificación con sus errores estándar. Menciona como limitación que la validación usa mesas simuladas y no los agentes reales de otros estudiantes.
- 8. Conclusiones: actualiza el grado de cumplimiento del objetivo general y los específicos según los resultados, e indica la versión final de FI y su decisión (campeón o baseline) con su respaldo estadístico.
- 2. Introducción, 4.1–4.6, Referencias: no los cambies salvo que contengan una afirmación que ahora sea falsa (por ejemplo, que FI usa una red neuronal); en ese caso corrige solo esa frase.

Cuando termines, responde con una lista de 5 líneas: qué secciones cambiaste, el número final de páginas y cualquier dato que no pudiste completar.

RESUMEN DEL ENTRENAMIENTO (salida final del script; es la única fuente de datos permitida)

---
# Resumen final — Entrenamiento FI v2

- Generado: 2026-11-19 06:13
- Motivo de parada: **Convergencia por meseta: 4 ciclos sin mejora significativa (z >= 2)**
- Ciclos completados: 5 | Generaciones CMA-ES: 145 | Tiempo total: 1.15 h
- Promociones de campeón: 1 (último en el ciclo 1)
- Versión final escrita en Agents/FI.cs: **campeón entrenado**

## Configuración

- Optimizador: sep-CMA-ES (covarianza diagonal) sobre los 182 parámetros, λ = 19, 96 mesas por candidato y generación, 29 generaciones por ciclo.
- Todos los candidatos de una generación juegan las mismas mesas (números aleatorios comunes). Mesas de 30 manos, stack 10 000, top 3 clasifica.
- Sin red neuronal: la MLP 16→12→3 (243 de los 427 parámetros originales, el 57 %) se eliminó. Solo aportaba un empujón pequeño a la decisión postflop y hacía el espacio de búsqueda demasiado grande para converger en una noche.
- Rangos: 182 parámetros. Preflop en [0,1] y a ±0.10 del valor hecho a mano, con orden de manos obligatorio (331 relaciones); 13 umbrales tácticos con rango propio (tabla abajo).
- Rivales de entrenamiento: JP2+Heur2+Station; JP+Heur2+Raiser+Random; JP3+Heur+Station; Heur3+Station+Raiser; FIbase+FIcamp+JP+Heur+Station; FIbase2+JP2+Raiser (25% de las mesas con 4-5 jugadores; las mesas con FI_base/FI_camp son autojuego: FI_base es el FI original, siempre fijo, y FI_camp el campeón actual, que solo cambia al promover).
- Rivales de validación: Repo (MiAgente+Rival+JP+Heur2); Ajenos (JPviejo+FIdegradado+Heur+Station+Raiser); Rival real (JP2+Heur2+Station); Integrados (Heur5); Espejo (FIbase2+JP+Heur+Station). MiAgente, Rival, jackpot viejo y FI degradado nunca aparecen en el entrenamiento.
- Promoción: mejora pareada vs campeón con z ≥ 2 y ningún lineup de validación peor que el baseline en más de 2 errores estándar. Parada: 4 ciclos sin promoción, paso del optimizador < 0.02, o validación peor que el campeón (z ≤ −2) dos ciclos seguidos.

## Evolución por ciclo (validación pareada, semillas nuevas en cada ciclo)

| Ciclo | Horas | Fitness entreno | Mesas/lineup | Δ vs campeón | z | Δ vs baseline | z | Estado |
|---:|---:|---:|---:|---:|---:|---:|---:|---|
| 1 | 0.24 | 0.796 | 600 | +1.9% | 2.40 | +1.9% | 2.40 | NUEVO_CAMPEON |
| 2 | 0.39 | 0.822 | 150 | +0.3% | 0.21 | +4.8% | 3.14 | MESETA (1/4) |
| 3 | 0.55 | 0.804 | 150 | -2.0% | -1.44 | -0.9% | -0.56 | MESETA (2/4) |
| 4 | 0.71 | 0.809 | 150 | +0.1% | 0.10 | +0.4% | 0.23 | MESETA (3/4) |
| 5 | 0.86 | 0.821 | 150 | -1.1% | -0.81 | +1.6% | 0.93 | MESETA (4/4) |

## Certificación final (FI con reloj real de 175 ms, 250 mesas por lineup, semillas nunca usadas)

| Lineup | Clasif% campeón | Clasif% baseline | Diferencia | Error estándar |
|---|---:|---:|---:|---:|
| Repo (MiAgente+Rival+JP+Heur2) | 63.6% | 61.6% | +2.0% | 2.9 |
| Ajenos (JPviejo+FIdegradado+Heur+Station+Raiser) | 83.6% | 71.6% | +12.0% | 2.5 |
| Rival real (JP2+Heur2+Station) | 70.8% | 66.8% | +4.0% | 2.3 |
| Integrados (Heur5) | 69.2% | 64.4% | +4.8% | 2.4 |
| Espejo (FIbase2+JP+Heur+Station) | 70.8% | 66.4% | +4.4% | 3.0 |
| **Media** | 71.6% | 66.2% | **+5.4%** | 1.2 (z = 4.63) |

Decisión: se queda el **campeon** (regla: campeón solo si le gana al baseline con z ≥ 1.0 en semillas nunca usadas; ante la duda se queda el baseline).

## Ablación: FI con y sin red neuronal (mismos pesos hechos a mano; Clasif%, 600 mesas por lineup)

| Variante | A Heur5 | B Mixto | C JP2+Heur | D Repo | Media |
|---|---|---|---|---|---|
| Con MLP (pesos hechos a mano) | 65.3 | 76.2 | 62.7 | 58.2 | 65.6 |
| Sin MLP (182 parametros) | 65.5 | 78.3 | 63.2 | 60.7 | 66.9 |

## Umbrales tácticos (baseline → final)

| Índice | Parámetro | Rango permitido | Baseline | Final |
|---:|---|---|---:|---:|
| 169 | Apertura base | [0.40, 0.80] | 0.590 | 0.663 |
| 170 | Apertura pendiente posicion | [0.00, 0.35] | 0.160 | 0.302 |
| 171 | 3-bet base | [0.60, 0.92] | 0.760 | 0.697 |
| 172 | 3-bet extra por subida | [0.00, 0.15] | 0.060 | 0.056 |
| 173 | Call subida base | [0.40, 0.80] | 0.580 | 0.437 |
| 174 | Call subida extra por subida | [0.00, 0.15] | 0.070 | 0.004 |
| 175 | Equidad minima 3-bet | [0.35, 0.75] | 0.540 | 0.649 |
| 176 | Piso umbral raise postflop | [0.35, 0.75] | 0.500 | 0.380 |
| 177 | Margen raise sobre neutral | [0.00, 0.30] | 0.140 | 0.084 |
| 178 | Bluff-catch vs maniaco | [0.00, 0.15] | 0.060 | 0.033 |
| 179 | Bluff-catch vs agresivo | [0.00, 0.10] | 0.030 | 0.046 |
| 180 | Implied odds flop | [0.00, 0.10] | 0.045 | 0.061 |
| 181 | Implied odds turn | [0.00, 0.08] | 0.025 | 0.033 |

## Parámetros que más cambiaron (relativo al ancho de su rango)

| Índice | Parámetro | Baseline | Final | Cambio / ancho |
|---:|---|---:|---:|---:|
| 174 | Call subida extra por subida | 0.070 | 0.004 | 43.7% |
| 170 | Apertura pendiente posicion | 0.160 | 0.302 | 40.5% |
| 126 | JJ | 0.860 | 0.779 | 40.4% |
| 42 | 55 | 0.600 | 0.675 | 37.7% |
| 51 | A5s | 0.670 | 0.744 | 37.1% |
| 173 | Call subida base | 0.580 | 0.437 | 35.7% |
| 159 | A5o | 0.580 | 0.649 | 34.6% |
| 102 | K9s | 0.690 | 0.756 | 32.9% |
| 83 | 87o | 0.420 | 0.355 | 32.5% |
| 113 | JTs | 0.720 | 0.656 | 31.9% |
| 71 | 87s | 0.510 | 0.574 | 31.8% |
| 145 | K4o | 0.440 | 0.503 | 31.4% |
| 112 | TT | 0.810 | 0.749 | 30.4% |
| 176 | Piso umbral raise postflop | 0.500 | 0.380 | 30.0% |
| 137 | Q9o | 0.580 | 0.639 | 29.7% |

Validación de rangos del vector final: **OK** (todos los parámetros dentro de rango y orden preflop respetado).

## Diagnóstico previo: las 22 versiones históricas de FI (Clasif%, cribado de 200-300 mesas por lineup)

| commit | A_Heur5 | B_Mixto | C_JP2Heur | D_Repo | E_Train | media_A_D |
|---|---|---|---|---|---|---|
| b718a6b | 70.5 | 80.5 | 62.0 | 60.0 | 60.5 | 68.2 |
| 179adc2 | 69.7 | 79.3 | 65.3 | 58.3 | 60.3 | 68.2 |
| a7436eb | 71.0 | 77.0 | 64.0 | 60.0 | 47.0 | 68.0 |
| b7722ca | 70.5 | 79.5 | 62.0 | 60.0 | 63.0 | 68.0 |
| 77d7a78 | 70.5 | 77.0 | 64.0 | 60.0 | 62.0 | 67.9 |
| 98f547b | 63.0 | 80.0 | 63.0 | 53.5 | 56.5 | 64.9 |
| 1342ef6 | 63.0 | 77.0 | 64.0 | 54.3 | 55.3 | 64.6 |
| 45fe618 | 58.5 | 78.0 | 61.5 | 54.0 | 70.0 | 63.0 |
| fb9e3ad | 62.5 | 76.0 | 59.0 | 53.5 | 69.5 | 62.8 |
| 228ffe1 | 62.7 | 74.7 | 59.7 | 53.7 | 72.0 | 62.7 |
| f94a63f | 59.0 | 74.5 | 58.0 | 52.0 | 66.5 | 60.9 |
| 09d42a8 | 52.7 | 75.0 | 59.0 | 48.3 | 81.0 | 58.8 |
| 0150085 | 51.3 | 70.7 | 56.7 | 47.0 | 70.7 | 56.4 |
| a54771e | 54.0 | 72.5 | 47.5 | 49.5 | 67.0 | 55.9 |
| e7d7959 | 52.5 | 68.0 | 53.5 | 47.5 | 64.0 | 55.4 |
| WORKING | 54.0 | 70.0 | 47.5 | 49.5 | 72.0 | 55.2 |
| 690b146 | 52.0 | 65.5 | 52.5 | 49.0 | 69.5 | 54.8 |
| 35b64ba | 53.0 | 66.7 | 51.7 | 46.0 | nan | 54.4 |
| f719425 | 51.5 | 66.0 | 50.5 | 46.0 | 62.5 | 53.5 |
| 987a2b8 | 58.0 | 62.0 | 43.5 | 45.5 | 58.5 | 52.2 |
| bc89e0e | 53.0 | 53.5 | 50.5 | 48.0 | 62.0 | 51.2 |
| 6c1e32b | 50.0 | 61.0 | 45.5 | 45.0 | 61.5 | 50.4 |

A–D son lineups con agentes integrados y del repo; E_Train es el ecosistema del entrenamiento viejo (jackpot×3 + Random×2). Las versiones entrenadas con el pipeline viejo solo ganan en E_Train: es la firma del sobreajuste.

---
