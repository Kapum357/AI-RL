@echo off
rem Laboratorio de entrenamiento. Sin limite de tiempo: termina cuando FI converge y escribe el campeon certificado en Agents\.
rem   .\entrenar.cmd                       entrena FI (--modo solo-fi)
rem   .\entrenar.cmd --modo conjunto       entrena FI y PokerDaemon (jackpot y Archimago congelados)
rem   .\entrenar.cmd --reiniciar           empieza de cero; sin el, reanuda desde Entrenamiento\resultados\estado.json
rem Todas las opciones: Entrenamiento\Program.cs
pushd "%~dp0"
dotnet run -c Release --project Entrenamiento -- %*
set "code=%ERRORLEVEL%"
popd
exit /b %code%
