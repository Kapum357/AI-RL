#!/usr/bin/env bash
# Laboratorio de entrenamiento (unico punto de entrada; reemplaza a entrenar-noche.sh).
#   bash entrenar.sh                 prueba rapida (30 s por fase)   |  bash entrenar.sh 300  |  bash entrenar.sh 30 --final
#   bash entrenar.sh --entrenar --modo solo-fi                        entrena solo FI
#   bash entrenar.sh --entrenar --modo conjunto --agentes FI,PokerDaemon --push
#   bash entrenar.sh --verificar | --prueba-humo
# Jefe Final Archimago (rival fijo y congelado, caja negra): Entrenamiento/rivales/boss/Assembly-CSharp.dll o --dir-managed <ruta>.
#   bash entrenar.sh --probar-archimago   carga, errores, latencia, throughput  |  --sin-archimago  degradacion EXPLICITA
# Sin limite de tiempo: termina cuando FI converge (--max-horas N es opcional). Si se corta, el mismo comando reanuda
# desde Entrenamiento/resultados/estado.json. jackpot permanece congelado.
cd "$(dirname "$0")" || exit 1
case " $* " in
  *" --entrenar "*|*" --modo "*|*" --agentes "*)
    git config user.name  >/dev/null || git config user.name  "FI Entrenamiento"
    git config user.email >/dev/null || git config user.email "fi-entrenamiento@users.noreply.github.com"
    export DOTNET_gcServer=1
    mkdir -p Entrenamiento/resultados
    dotnet build Entrenamiento -c Release --nologo -v q || { echo "La solucion no compila."; exit 1; }
    dotnet run -c Release --no-build --project Entrenamiento -- "$@" 2>&1 | tee -a Entrenamiento/resultados/consola.log
    exit "${PIPESTATUS[0]}" ;;
esac
exec dotnet run -c Release --project Entrenamiento -- "$@"
