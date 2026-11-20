@echo off
rem Laboratorio de entrenamiento (proyecto Entrenamiento). Ejemplos, desde PowerShell o cmd:
rem   .\entrenar.cmd          cada prueba corre 30 s (prueba rapida original)
rem   .\entrenar.cmd 300      cada prueba corre 300 s (resultados mas precisos)
rem   .\entrenar.cmd 30 --final   la prueba B simula la MESA FINAL (solo gana el 1.o)
rem Entrenamiento unificado (sin limite de tiempo; converge cuando FI converge; jackpot siempre congelado):
rem   .\entrenar.cmd --entrenar --modo solo-fi
rem   .\entrenar.cmd --entrenar --modo conjunto --agentes FI,PokerDaemon --push
rem   .\entrenar.cmd --verificar        autoprueba de rangos      |  .\entrenar.cmd --prueba-humo   smoke test
rem Otras opciones: --mesas-cert 250  --reiniciar  --max-horas N (opcional, apagado por defecto)
rem Jefe Final Archimago (rival fijo y congelado, caja negra): Entrenamiento\rivales\boss\Assembly-CSharp.dll o --dir-managed <ruta>
rem   .\entrenar.cmd --probar-archimago   carga, errores, latencia y throughput  |  --sin-archimago  degradacion EXPLICITA
pushd "%~dp0"
set "DOTNET_gcServer=1"
dotnet run -c Release --project Entrenamiento -- %*
set "code=%ERRORLEVEL%"
popd
exit /b %code%
