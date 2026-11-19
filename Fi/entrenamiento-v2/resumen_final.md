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
