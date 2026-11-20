using System;

/// <summary>
/// Rangos logicos de los 22 parametros de jackpot (region // &lt;AUTO-PARAMS&gt; de Agents/jackpot.cs), segun su uso real en el codigo.
/// En la corrida actual jackpot esta CONGELADO (nunca se escribe Agents/jackpot.cs). Estos rangos existen para que una corrida
/// futura que lo incluya no vuelva a producir valores sin sentido fisico (p. ej. priors de probabilidad negativos).
/// A diferencia de FI/PokerDaemon, aqui las invariantes se exigen SIEMPRE: el baseline actual viene de un entrenamiento sin cotas
/// y no es una referencia logica valida (--verificar informa sus violaciones; Reparar(baseline) da el punto factible mas cercano).
/// </summary>
public sealed class RangosJackpot : RangosAcotados
{
    public const int Total = 22;

    public static readonly (string Nombre, double Min, double Max)[] Caja =
    {
        ("Margen raise sin apuesta (sobre parte justa)", -0.15, 0.40), // 0  umbralSubir = justa + p0 (+...)
        ("Margen raise ante apuesta",                    -0.10, 0.50), // 1
        ("Extra por apuesta adicional en la calle",       0.00, 0.20), // 2  mas apuestas -> rango mas fuerte, nunca mas suelto
        ("Prior VPIP",                                    0.05, 0.90), // 3  probabilidad
        ("Prior agresion",                                0.05, 0.90), // 4  probabilidad
        ("Prior fold",                                    0.05, 0.90), // 5  probabilidad
        ("Peso del prior (manos virtuales)",              2.00, 25.0), // 6
        ("Probabilidad de c-bet",                         0.00, 1.00), // 7  probabilidad
        ("Odds implicitas flop",                         -0.05, 0.10), // 8  sumadas a la equity contra pot odds
        ("Odds implicitas turn",                         -0.05, 0.08), // 9
        ("Ajuste river (sin odds implicitas reales)",    -0.05, 0.05), // 10
        ("Ajuste cerrar si va comodo (mas apretado)",     0.00, 0.25), // 11 >0 = jugar mas apretado
        ("Ajuste abrir si va fuera (mas suelto)",        -0.25, 0.00), // 12 <0 = jugar mas suelto
        ("Margen de burbuja (fichas)",                    100,  2000), // 13
        ("Umbral de fold de rivales para c-bet",          0.15, 0.70), // 14 tasa de fold minima para farolear
        ("Multiplicador PFR rango 3-bet",                 0.30, 1.00), // 15 rango tras 2+ subidas = fraccion del PFR
        ("Piso de rango tras 2+ subidas",                 0.02, 0.30), // 16 fraccion superior de manos
        ("Piso de rango tras 1 subida",                   0.05, 0.50), // 17
        ("Piso de rango de quien pago",                   0.10, 0.70), // 18
        ("Piso de rango sin accion voluntaria",           0.20, 1.00), // 19
        ("Base de rechazo de manos sin pareja",           0.15, 1.30), // 20 Clamp(p20 - agr, 0.15, 0.8): agr en [0,1)
        ("Base de rechazo de una pareja",                 0.05, 0.90), // 21 Clamp(p21 - agr/2, 0.05, 0.4)
    };

    public override string Agente => "jackpot";

    public RangosJackpot(double[] baseline) : base(baseline, Caja)
    {
        // Mas agresion mostrada -> rango mas estrecho: piso(2+ subidas) <= piso(1 subida) <= piso(pago) <= piso(sin accion).
        Exigir(16, 17);
        Exigir(17, 18);
        Exigir(18, 19);
        // Los odds implicitos decrecen con las calles que faltan: river <= turn <= flop.
        Exigir(10, 9);
        Exigir(9, 8);
    }
}
