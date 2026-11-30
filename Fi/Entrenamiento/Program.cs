using System;
using System.Globalization;
using System.IO;
using System.Linq;

// LABORATORIO DE ENTRENAMIENTO (AgentsPoker SDK v0.4.0): entrenar.cmd / entrenar.sh [opciones]; ver Opciones.
// Estado reanudable: Entrenamiento/resultados/ | versiones viejas usadas como rivales: Entrenamiento/rivales/
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
try
{
    new Entrenador(Opciones.Leer(args)).Ejecutar();
    return 0;
}
catch (Exception ex) when (ex is ArgumentException || ex is InvalidDataException || ex is ArchimagoNoDisponibleException)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}

/// <summary>Opciones de la linea de comandos.</summary>
public sealed class Opciones
{
    public string Modo = "solo-fi";                     // --modo solo-fi | conjunto (FI + PokerDaemon)
    public bool Reiniciar, SinArchimago;                // --reiniciar (empieza de cero)  --sin-archimago (degradacion explicita)
    public double MaxHoras = double.PositiveInfinity;   // --max-horas: techo opcional; al llegar certifica lo mejor
    public int MaxCiclos = int.MaxValue;                // --max-ciclos: pausa reanudable
    public double MinutosCiclo = 20.0;                  // --minutos-ciclo
    public int MesasValIni = 150, MesasValMax = 600;    // --mesas-val (Fast Screen)  --mesas-val-max (confirmacion)
    public int MesasCert = 250;                         // --mesas-cert
    public int? GensPorCiclo, MesasPorCandidato;        // --gens-ciclo  --mesas-candidato (por defecto, segun la maquina)
    public int Hilos;                                   // --hilos (0 = todos)
    public string DirResultados, DirAgents, DirManaged; // --resultados  --agents-dir  --dir-managed (carpeta de Archimago)

    public static Opciones Leer(string[] args)
    {
        var op = new Opciones();
        for (int i = 0; i < args.Length; i++)
        {
            string Valor() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} necesita un valor.");
            switch (args[i].ToLowerInvariant())
            {
                case "--entrenar": break; // compatibilidad: entrenar es lo unico que hace el laboratorio
                case "--modo": op.Modo = Valor().ToLowerInvariant(); break;
                case "--reiniciar": op.Reiniciar = true; break;
                case "--sin-archimago": op.SinArchimago = true; break;
                case "--max-horas": op.MaxHoras = Numero(Valor()); break;
                case "--max-ciclos": op.MaxCiclos = Entero(Valor()); break;
                case "--minutos-ciclo": op.MinutosCiclo = Numero(Valor()); break;
                case "--mesas-val": op.MesasValIni = Entero(Valor()); break;
                case "--mesas-val-max": op.MesasValMax = Entero(Valor()); break;
                case "--mesas-cert": op.MesasCert = Entero(Valor()); break;
                case "--gens-ciclo": op.GensPorCiclo = Entero(Valor()); break;
                case "--mesas-candidato": op.MesasPorCandidato = Entero(Valor()); break;
                case "--hilos": op.Hilos = Entero(Valor()); break;
                case "--resultados": op.DirResultados = Valor(); break;
                case "--agents-dir": op.DirAgents = Valor(); break;
                case "--dir-managed": op.DirManaged = Valor(); break;
                default: throw new ArgumentException($"Opcion desconocida: {args[i]}");
            }
        }
        if (op.Modo != "solo-fi" && op.Modo != "conjunto") throw new ArgumentException("--modo debe ser solo-fi o conjunto.");
        if (op.MesasValIni < 2 || op.MesasValMax < op.MesasValIni) throw new ArgumentException("--mesas-val debe ser >= 2 y <= --mesas-val-max.");
        return op;
    }

    private static double Numero(string t) =>
        double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0 && double.IsFinite(v)
            ? v : throw new ArgumentException($"Se esperaba un numero > 0 (recibido '{t}').");

    private static int Entero(string t) =>
        int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v > 0
            ? v : throw new ArgumentException($"Se esperaba un entero > 0 (recibido '{t}').");
}
