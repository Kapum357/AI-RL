# boss/ — Archimago (Jefe Final del torneo), rival fijo y congelado

El laboratorio carga a **Archimago** como caja negra, por reflexión, desde el `Assembly-CSharp.dll` del build oficial del torneo.
No se decompila, no se copia su lógica y no se entrena ni se modifica. Es el rival de la **mesa final** (6 jugadores, solo gana el 1.º).

## Qué poner aquí

Solo un archivo (516 KB; el blueprint CFR va embebido en el propio DLL):

```
Entrenamiento/rivales/boss/Assembly-CSharp.dll
```

Cópialo desde `AgentsPoker_Win64_<fecha>/ElementalPoker_Data/Managed/Assembly-CSharp.dll`.
Esta carpeta **no se versiona** (ver `.gitignore`): el binario pertenece al build oficial.

## Otras formas de indicar la ruta (en este orden de prioridad)

1. Flag `--dir-managed <ruta a ElementalPoker_Data/Managed>`
2. Variable de entorno `ARCHIMAGO_MANAGED`
3. Esta carpeta (`boss/`)

Las dependencias que el runtime no encuentre se resuelven desde esa misma carpeta. `AgentsPoker.Core` nunca se carga dos veces:
Archimago comparte los tipos del laboratorio (`lib/AgentsPoker.Core.dll`, v0.4.0, idéntica a la del build).

## Si falta o falla

Entrenar sin el binario **falla con un mensaje claro** (nunca se inventa un Archimago sustituto).
`--sin-archimago` es la única degradación permitida y es explícita: quita de entrenamiento, validación y certificación
todos los lineups con Archimago, y el informe lo declara.

## Comprobaciones

```
dotnet run -c Release --project Entrenamiento -- --probar-archimago    # carga, errores del motor, latencia y throughput
dotnet run -c Release --project Entrenamiento -- --verificar           # incluye carga e instanciación de Archimago
```
