# Resumen final — Entrenamiento unificado

- Generado: 2026-11-20 04:07 | Modo: **conjunto** | Agentes entrenados: FI, PokerDaemon | jackpot: **congelado**
- Motivo de parada (gobernado solo por FI): **Convergencia por meseta: 4 ciclos sin mejora significativa (z >= 2)**
- Ciclos: 4 | Tiempo total: 2.90 h

## Configuración

- Optimizador: sep-CMA-ES (covarianza diagonal) por agente, en [0,1]^n con reparación a los rangos lógicos. Todos los candidatos de una generación juegan las mismas mesas (números aleatorios comunes). Mesas de 30 manos, stack 10 000, top 3 clasifica.
- Jefe Final **Archimago**: incluido como rival FIJO y CONGELADO (caja negra cargada desde Assembly-CSharp.dll; jamás se modifica ni se entrena) en 22% de los lineups de entrenamiento y en la validación/certificación. Las mesas con Archimago se juegan con reglas de MESA FINAL (solo clasifica el 1.º; los agentes ven IsFinalTable = true), por lo que ahí Clasif% = Gana%.
- Rivales de entrenamiento (peso de muestreo; 25% de mesas de 4-5 jugadores, Archimago nunca se recorta; FI_base fijo, FI_camp y PokerDaemon_camp solo cambian al promover): PDcamp+JP2+Heur+Station ×1; JP+Heur2+Raiser+Random ×1; PDcamp+JP+Heur+Station+Raiser ×1; Heur3+Station+Raiser ×1; FIbase+FIcamp+PDcamp+JP+Heur ×1; FIbase2+JP2+Raiser ×1; PDcamp2+JP+Heur+Random ×1; MesaFinal_Real (Archimago+PDcamp+JP+Heur+Station) [final] ×1; MesaFinal_Dura (Archimago+FIbase+FIcamp+PDcamp+JP) [final] ×1.
- Rivales de validación: Repo (MiAgente+Rival+JP+Heur2); Ajenos (JPviejo+FIdegradado+Heur+Station+Raiser); Rivales reales (PDbase+JP2+Heur+Station); Integrados (Heur5); Espejo (FIbase2+PDbase+JP+Heur); MesaFinal_Boss (Archimago+PDbase+JP+Heur2) [final]. MiAgente, Rival, jackpot_v0 y FI_degradado nunca aparecen al entrenar.
- Promoción: z ≥ 2 pareado vs campeón (z ≥ 2.3 si se amplió de 150 a 600 mesas/lineup) y ningún lineup peor que el baseline en más de 2 SE. Parada de FI: 4 ciclos sin promoción, paso CMA < 0.02 o z ≤ −2 dos ciclos seguidos (rollback). El agente secundario usa los mismos criterios pero solo se congela localmente.
- Certificación: reloj real y semillas nunca usadas; solo se escribe `Agents/<Agente>.cs` si el campeón vence al baseline con z ≥ 1.0 y pasa `Validar()`.

## FI

- Parámetros entrenables: 182 | invariantes de orden: 338 | congelados: PresupuestoSimulacionMs, TablaRangoRivales (Monte Carlo 1 000 000 sims/mano)
- Generaciones: 52 (λ = 19, 45 mesas por candidato, 13 por ciclo) | Promociones: 0 (último en el ciclo 0)
- Versión final: **baseline** — ningun candidato fue promovido

| Ciclo | Horas | Fitness | Mesas/lineup | Δ vs campeón | z | Δ vs baseline | z | Estado |
|---:|---:|---:|---:|---:|---:|---:|---:|---|
| 1 | 0.54 | 0.766 | 150 | -1.8% | -1.53 | -1.8% | -1.53 | MESETA (1/4) |
| 2 | 1.27 | 0.664 | 150 | -1.3% | -1.00 | -1.3% | -1.00 | MESETA (2/4) |
| 3 | 2.01 | 0.640 | 150 | -2.7% | -1.86 | -2.7% | -1.86 | MESETA (3/4) |
| 4 | 2.77 | 0.697 | 150 | -1.3% | -0.98 | -1.3% | -0.98 | MESETA (4/4) |

### Última validación (sin certificación: ningún candidato superó al baseline; se muestra el candidato CMA-ES vs el baseline)

| Lineup | Clasif% candidato | Clasif% baseline | Diferencia | SE | Gana% candidato | Gana% baseline | Top3% candidato | Top3% baseline |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Repo (MiAgente+Rival+JP+Heur2) | 74.7% | 76.0% | -1.3% | 2.8 | 33.3% | 31.3% | 74.7% | 76.0% |
| Ajenos (JPviejo+FIdegradado+Heur+Station+Raiser) | 73.3% | 74.7% | -1.3% | 3.1 | 30.0% | 34.0% | 73.3% | 74.7% |
| Rivales reales (PDbase+JP2+Heur+Station) | 62.7% | 60.7% | +2.0% | 4.3 | 31.3% | 32.7% | 62.7% | 60.7% |
| Integrados (Heur5) | 71.3% | 70.0% | +1.3% | 2.8 | 30.7% | 31.3% | 71.3% | 70.0% |
| Espejo (FIbase2+PDbase+JP+Heur) | 46.7% | 52.0% | -5.3% | 3.1 | 24.0% | 22.7% | 46.7% | 52.0% |
| MesaFinal_Boss (Archimago+PDbase+JP+Heur2) **[mesa final: Clasif% = Gana%]** | 23.3% | 26.7% | -3.3% | 3.6 | 23.3% | 26.7% | 56.7% | 65.3% |
| **Media** | 58.7% | 60.0% | **-1.3%** | 1.4 (z = -0.98) | | | | |

**Mesa final contra Archimago** (150 mesas): Gana% (1.er puesto) candidato **23.3%** vs baseline 26.7% (base de azar 1/6 = 16.7%) | Top-3 56.7% vs 65.3% | diferencia de Gana% -3.3% ± 3.6 (1 SE).

### Parámetros que más cambiaron (relativo al ancho de su rango)

| Índice | Parámetro | Rango | Baseline | Final | Cambio / ancho |
|---:|---|---|---:|---:|---:|
| 0 | 22 | [0.43, 0.63] | 0.525 | 0.525 | 0.0% |
| 1 | 32s | [0.16, 0.36] | 0.260 | 0.260 | 0.0% |
| 2 | 42s | [0.16, 0.36] | 0.260 | 0.260 | 0.0% |
| 3 | 52s | [0.24, 0.44] | 0.337 | 0.337 | 0.0% |
| 4 | 62s | [0.19, 0.39] | 0.290 | 0.290 | 0.0% |
| 5 | 72s | [0.23, 0.43] | 0.329 | 0.329 | 0.0% |
| 6 | 82s | [0.25, 0.45] | 0.345 | 0.345 | 0.0% |
| 7 | 92s | [0.25, 0.45] | 0.348 | 0.348 | 0.0% |
| 8 | T2s | [0.26, 0.46] | 0.361 | 0.361 | 0.0% |
| 9 | J2s | [0.34, 0.54] | 0.440 | 0.440 | 0.0% |
| 10 | Q2s | [0.34, 0.54] | 0.440 | 0.440 | 0.0% |
| 11 | K2s | [0.43, 0.63] | 0.529 | 0.529 | 0.0% |
| 12 | A2s | [0.45, 0.65] | 0.548 | 0.548 | 0.0% |
| 13 | 32o | [0.08, 0.28] | 0.175 | 0.175 | 0.0% |
| 14 | 33 | [0.43, 0.63] | 0.525 | 0.525 | 0.0% |

Validación de rangos del vector final: **OK**.

## PokerDaemon

- Parámetros entrenables: 11 | invariantes de orden: 3 | congelados: PresupuestoMs, Preflop169 (Monte Carlo offline), MLP postflop 27-24-1 (W1, B1, W2, B2)
- Generaciones: 52 (λ = 11, 46 mesas por candidato, 13 por ciclo) | Promociones: 0 (último en el ciclo 0)
- Congelado localmente: Convergencia por meseta: 4 ciclos sin mejora significativa (z >= 2)
- Versión final: **baseline** — ningun candidato fue promovido

| Ciclo | Horas | Fitness | Mesas/lineup | Δ vs campeón | z | Δ vs baseline | z | Estado |
|---:|---:|---:|---:|---:|---:|---:|---:|---|
| 1 | 0.67 | 0.663 | 150 | -3.8% | -1.98 | -3.8% | -1.98 | MESETA (1/4) |
| 2 | 1.40 | 0.686 | 150 | +1.1% | 0.61 | +1.1% | 0.61 | MESETA (2/4) |
| 3 | 2.14 | 0.677 | 150 | +1.1% | 0.58 | +1.1% | 0.58 | MESETA (3/4) |
| 4 | 2.90 | 0.643 | 150 | +1.8% | 0.90 | +1.8% | 0.90 | MESETA (4/4) |

### Última validación (sin certificación: ningún candidato superó al baseline; se muestra el candidato CMA-ES vs el baseline)

| Lineup | Clasif% candidato | Clasif% baseline | Diferencia | SE | Gana% candidato | Gana% baseline | Top3% candidato | Top3% baseline |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Repo (MiAgente+Rival+JP+Heur2) | 59.3% | 58.0% | +1.3% | 5.2 | 9.3% | 12.0% | 59.3% | 58.0% |
| Ajenos (JPviejo+FIdegradado+Heur+Station+Raiser) | 72.7% | 64.0% | +8.7% | 4.8 | 2.7% | 2.0% | 72.7% | 64.0% |
| Rivales reales (PDbase+JP2+Heur+Station) | 54.0% | 54.0% | +0.0% | 5.0 | 11.3% | 10.0% | 54.0% | 54.0% |
| Integrados (Heur5) | 60.0% | 64.7% | -4.7% | 4.7 | 10.0% | 14.0% | 60.0% | 64.7% |
| Espejo (FIbase2+PDbase+JP+Heur) | 60.7% | 53.3% | +7.3% | 5.1 | 8.7% | 11.3% | 60.7% | 53.3% |
| MesaFinal_Boss (Archimago+PDbase+JP+Heur2) **[mesa final: Clasif% = Gana%]** | 22.0% | 24.0% | -2.0% | 4.2 | 22.0% | 24.0% | 41.3% | 44.7% |
| **Media** | 54.8% | 53.0% | **+1.8%** | 2.0 (z = 0.90) | | | | |

**Mesa final contra Archimago** (150 mesas): Gana% (1.er puesto) candidato **22.0%** vs baseline 24.0% (base de azar 1/6 = 16.7%) | Top-3 41.3% vs 44.7% | diferencia de Gana% -2.0% ± 4.2 (1 SE).

### Parámetros que más cambiaron (relativo al ancho de su rango)

| Índice | Parámetro | Rango | Baseline | Final | Cambio / ancho |
|---:|---|---|---:|---:|---:|
| 0 | KExploracion (UCB1) | [0.20, 1.50] | 0.500 | 0.500 | 0.0% |
| 1 | FactorSigma (utilidad de torneo) | [0.50, 2.00] | 1.000 | 1.000 | 0.0% |
| 2 | Modelo tB preflop (apostar) | [0.00, 0.98] | 0.660 | 0.660 | 0.0% |
| 3 | Modelo tR preflop (subir) | [0.00, 0.98] | 0.670 | 0.670 | 0.0% |
| 4 | Modelo tC preflop (seguir) | [0.00, 0.98] | 0.540 | 0.540 | 0.0% |
| 5 | Modelo tB postflop (apostar) | [0.00, 0.98] | 0.860 | 0.860 | 0.0% |
| 6 | Modelo tR postflop (subir) | [0.00, 0.98] | 0.730 | 0.730 | 0.0% |
| 7 | Modelo tC postflop (seguir) | [0.00, 0.98] | 0.010 | 0.010 | 0.0% |
| 8 | Modelo pendiente pot odds | [0.10, 1.50] | 0.600 | 0.600 | 0.0% |
| 9 | Modelo tau preflop | [0.01, 0.35] | 0.030 | 0.030 | 0.0% |
| 10 | Modelo tau postflop | [0.01, 0.35] | 0.130 | 0.130 | 0.0% |

Validación de rangos del vector final: **OK**.

