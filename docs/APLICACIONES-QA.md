# Apertura de aplicaciones · QA local del 23 de diciembre de 2026

Se actualizó la instalación local en `dist/app` desde `develop`, sin respaldo y con Jarvis cerrado, por indicación del propietario. La autorización corresponde a la actualización local. No se publicó ni se modificó el arranque del micrófono. El esquema local seguía en la versión 3. Las migraciones existentes a la versión 5 pasaron la comprobación de integridad en memoria.

## Evidencia

| Comprobación | Resultado | Registro local |
| --- | --- | --- |
| Regresión de comandos, voz transcrita y selección | 236 correctas, cero fallos y cero omitidas | [Regresión](../dist/qa-apps-regresion.log) |
| Modelo habilitado y catálogo de Windows | «Ruvik», «Rujavick» y la frase con «hace rato» seleccionaron Ruhavik en 813, 818 y 671 ms. La negación y el permiso denegado no lanzaron ninguna aplicación. | [Pruebas con Gemini](../dist/qa-apps-live.log) |
| Primera apertura | 25 de 26 pruebas correctas. BlueStacks registró un bloqueo del procesador virtual. El servicio informó que la carga quedó sin confirmar. | [Ejecución con cobertura](../dist/qa-apps-live.log) |
| Reintento aislado después del cierre por el propietario | Una apertura confirmada en segundo plano en 20,68 s. La pregunta por la última aplicación devolvió Ruhavik en 3,00 s. El olvido eliminó la referencia. | [Reintento](../dist/qa-apps-retry.log) |
| Mutación dirigida | Se detectaron 6 de 6 cambios en la validación de herramientas y el control de ejecuciones repetidas. | [Mutaciones](../dist/qa-apps-mutations.log) |

Los conjuntos se solapan. La prueba de voz comienza con el texto transcrito, sin grabar audio. La observación de BlueStacks depende de que el registro del reproductor informe el paquete, la instancia y el proceso. No se verificó el contenido interno de Ruhavik.

La primera ejecución instrumentada cubrió 173 de 233 líneas (74,2 %) de los cuatro archivos de producción nuevos. Las complejidades máximas por clase declaradas por Cobertura fueron 70 en ApplicationCatalog, 44 en EmulatorLaunch, 36 en ApplicationDecision y 34 en Applications. El reintento aislado no se sumó a la cobertura. Se propone exigir al menos un 90 % antes de una publicación general por el riesgo de ejecutar una acción de escritorio equivocada, con validación específica de cada ruta de autorización, cancelación, ambigüedad y cambio del acceso. Faltan pruebas de extremo a extremo de varias de esas rutas y de los módulos previos de Gmail, pestañas y Codex. No hay un SLO de apertura definido.

Las DLL instaladas se compararon por SHA-256 con las del proyecto de pruebas. Los prefijos verificados fueron `22F4454B3074A7AF` (Itachi.Core), `F904F950AC8A1A46` (Itachi.Hands) y `E8B9FD063D78F43D` (ItachiCore).

## Reproducción en Windows

Ejecutar en PowerShell desde ITACHI con .NET 10 y las dependencias restauradas. El primer recorrido usa el catálogo del propietario y requiere el acceso real a Ruhavik. Las mutaciones usan una copia aislada de los archivos fuente dentro de dist.

```powershell
$project = 'tests/Itachi.Tests/Itachi.Tests.csproj'
$env:JARVIS_CATALOG_QA = '1'
$filter = 'FullyQualifiedName~Itachi.Tests.CommandTests.|(FullyQualifiedName~Itachi.Tests.LaunchCommandTests.&FullyQualifiedName!~DesktopLinksKeepTheirLaunchArguments)|FullyQualifiedName~Itachi.Tests.FusionTests.Spanish_windows_operations|(FullyQualifiedName~ApplicationResolutionTests&FullyQualifiedName!~Launch_once_then_recall_and_forget&FullyQualifiedName!~Real_provider_selects_without_effects&FullyQualifiedName!~Canonical_grant_applies_to_misheard_application)'
dotnet test $project -c Release --no-restore --filter $filter
& .\scripts\Test-ApplicationMutations.ps1
```

El segundo recorrido requiere autorización para usar Gemini y abrir la aplicación real. Ejecutarlo en una sesión independiente con BlueStacks cerrado. Las pruebas consultan la configuración habilitada y el almacén de credenciales local, con un registro de acciones temporal separado.

```powershell
$env:JARVIS_CATALOG_QA = '1'
$env:JARVIS_MODEL_QA = (Resolve-Path -LiteralPath '.\data').Path
$env:JARVIS_LAUNCH_QA = 'Ruhavik'
try {
    dotnet test tests/Itachi.Tests/Itachi.Tests.csproj -c Release --no-restore --filter 'FullyQualifiedName~ApplicationResolutionTests' --collect:'XPlat Code Coverage' --results-directory .\dist\qa-apps --logger 'console;verbosity=detailed'
} finally {
    Remove-Item Env:\JARVIS_LAUNCH_QA,Env:\JARVIS_MODEL_QA,Env:\JARVIS_CATALOG_QA -ErrorAction SilentlyContinue
}
```

Los escenarios de aceptación están en [APLICACIONES.feature](APLICACIONES.feature).
