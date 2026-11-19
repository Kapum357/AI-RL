#!/usr/bin/env bash
# Entrenamiento v2 de FI hasta converger (pensado para un Codespace de GitHub).
# Uso: bash Fi/entrenar-noche.sh [horas_techo]   (por defecto 11 h; un Codespace vive como maximo 12 h)
# Si el Codespace se apaga, vuelve a correr el mismo comando: reanuda desde entrenamiento-v2/estado.json.
set -uo pipefail
cd "$(dirname "$0")"
HORAS="${1:-11}"

git config user.name  >/dev/null || git config user.name  "FI Entrenamiento v2"
git config user.email >/dev/null || git config user.email "fi-entrenamiento-v2@users.noreply.github.com"
git pull --rebase --autostash origin "$(git rev-parse --abbrev-ref HEAD)" || echo "Aviso: no se pudo hacer pull; sigo con la copia local."

dotnet build Entrenamiento -c Release --nologo -v q || { echo "La solucion no compila."; exit 1; }

export DOTNET_gcServer=1
mkdir -p entrenamiento-v2
dotnet run -c Release --no-build --project Entrenamiento -- --v2 --horas "$HORAS" --push 2>&1 | tee -a entrenamiento-v2/consola.log

echo
echo "Resumen: $(pwd)/entrenamiento-v2/resumen_final.md"
echo "Prompt para Claude en Word: $(pwd)/entrenamiento-v2/prompt_claude_word.md"
