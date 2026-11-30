#!/usr/bin/env bash
# Laboratorio de entrenamiento. Sin limite de tiempo: termina cuando FI converge y escribe el campeon certificado en Agents/.
#   bash entrenar.sh                       entrena FI (--modo solo-fi)
#   bash entrenar.sh --modo conjunto       entrena FI y PokerDaemon (jackpot y Archimago congelados)
#   bash entrenar.sh --reiniciar           empieza de cero; sin el, reanuda desde Entrenamiento/resultados/estado.json
# Todas las opciones: Entrenamiento/Program.cs
cd "$(dirname "$0")" || exit 1
exec dotnet run -c Release --project Entrenamiento -- "$@"
