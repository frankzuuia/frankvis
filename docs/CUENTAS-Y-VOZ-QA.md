# Cuentas, voz, Excel y ventanas en Windows

## Qué mide el panel

GitHub, Calendario y Drive muestran el último estado del conector de Jarvis y requieren sus propios permisos. Al pulsar la fila se abre Conexiones. ChatGPT indica una sesión local identificada por Codex. Esto no comprueba cuota ni acceso al historial de ChatGPT.

MCP cuenta sesiones activas de servidores habilitados sobre servidores configurados, incluidos los desactivados en el total. Skills cuenta guías con al menos una prueba funcional registrada sobre guías instaladas válidas. No garantiza todos los requisitos. El panel lee comprobantes existentes cada cinco segundos mientras está visible. La sesión de Codex se consulta como máximo una vez cada 30 segundos. Una consulta explícita del inventario vuelve a comprobar las herramientas.

## Reproducción

En PowerShell 7 desde la raíz del proyecto con .NET 10, Excel y los modelos instalados, ejecutar cada script en un proceso nuevo. El caso de integración requiere una sesión de ChatGPT en Codex y las dos guías públicas del perfil de pruebas, con un comprobante funcional. Las pruebas de intención y lectura consumen solicitudes de Gemini. Las de voz local sintetizan archivos PCM sin micrófono. Dejar libre el primer plano durante la prueba de Excel. Solo se modifica el libro temporal.

```powershell
dotnet build src/Itachi.Spatial -c Release
dotnet build tests/Itachi.Tests -c Release
pwsh -NoProfile -File scripts/Test-SpanishWake.ps1
pwsh -NoProfile -File scripts/Test-JarvisPanel.ps1
pwsh -NoProfile -File scripts/Test-ApplicationMutations.ps1 -Recovery
pwsh -NoProfile -File scripts/Test-ApplicationMutations.ps1 -Foreground
$env:JARVIS_INVENTORY_QA = (Resolve-Path data).Path
$env:JARVIS_MODEL_QA = $env:JARVIS_INVENTORY_QA
$env:JARVIS_BOUND_QA = $env:JARVIS_INVENTORY_QA
$env:JARVIS_CODEX_CLI_QA = (Get-Command codex.exe).Source
$env:ITACHI_MODELS = (Resolve-Path models).Path
$env:JARVIS_WAKE_QA = (Resolve-Path dist/qa-skills/wake).Path
$env:JARVIS_FORMULA_QA = "1"
$env:JARVIS_VISIBLE_BOOK_QA = "1"
$env:JARVIS_FOREGROUND_QA = "1"
$env:JARVIS_INVENTORY_LIVE_QA = "gemini-4-live"
$env:JARVIS_LIVE_READING_QA = "gemini-4-live"
$filter = 'FullyQualifiedName~Foreground_|FullyQualifiedName~AgentGoalTests|FullyQualifiedName~Recorded_navigation_uses_the_same_path|FullyQualifiedName~Recovery_|FullyQualifiedName~Inventory_|FullyQualifiedName~CodexDestination_|FullyQualifiedName~Desktop_exit_binding_is_exact|FullyQualifiedName~Desktop_quit_stops_only|FullyQualifiedName~WindowFocusTests|FullyQualifiedName~Spanish_windows_operations'
dotnet test tests/Itachi.Tests -c Release --filter $filter --collect 'XPlat Code Coverage' --logger trx --results-directory dist/qa-skills/inventory -- DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Include="[ItachiCore]*,[Itachi.Hands]*"
pwsh -NoProfile -File scripts/Test-JarvisPanel.ps1 -Installed
```

Para repetir la prueba de primer plano, dejar libre el escritorio, cerrar el diálogo de versión de Windows si estaba abierto y usar Brave con su ejecutable instalado. La prueba crea un perfil temporal de navegador con dos páginas locales y un acceso directo temporal al diálogo de versión. También abre una carpeta y un XLSX temporales. Las pruebas de Excel evitan escribir sobre libros del propietario. La activación comercial de Office está fuera del alcance.

## Evidencia local del 26 de diciembre

- Hay 102 pruebas distintas con último resultado aprobado en `dist/qa-skills/inventory`. El recuento combina `accounts-final.trx` (38/40), `recovery-verified.trx` (65/66), `excel-and-replay.trx` (4/4), `visible-export.trx` (1/1), `focus-verified.trx` (63/63) y `cold-export.trx` (1/1). Es un consolidado tras correcciones. No se ejecutó toda la suite del repositorio.
- En la ejecución conjunta de 63 casos se comprobaron el acceso directo con nombre ajeno al ejecutable, la reutilización de carpeta, las pestañas de Brave desde las herramientas de aplicaciones y ventanas, el control de pestaña nueva y la restauración de Excel. La prueba de Brave usó páginas locales. No se comprobó toda combinación de sitios, redirecciones, versiones de Office ni emuladores. La activación de un paquete real en BlueStacks sigue sin prueba de extremo a extremo.
- Excel verificó la ruta completa del XLSX temporal, la hoja en blanco, el rechazo de contenido cambiado y el borrado de tres celdas preservando el formato y el valor vecino. La asociación de Windows se comprobó con el archivo minimizado y otra ruta de igual nombre. El intento anterior en `focus-final.trx` dejó sin confirmar la apertura. Las repeticiones registraron una ventana, ruta correcta, primer plano y ausencia de diálogo. No se pudo atribuir ese fallo intermitente a la licencia. Windows puede abrir Excel con recuperación de sesión.
- En `foreground-mutations.log` las cuatro mutaciones de dominio, ruta, nombre de archivo y ventana inválida fueron detectadas. Para el módulo nuevo BrowserFocus el objetivo de líneas es el 80 % y se exigen los recorridos críticos reales. Quedan ramas dependientes de errores de accesibilidad o navegadores sin control nativo. Coverlet midió 53/65 líneas (81,5 %) y complejidad ciclomática máxima 32. En Win se observaron 94/118 líneas. Estas cifras no representan cobertura global.
- `dist/qa-skills/installed-panel.log` registra el servicio y panel instalados en un perfil separado, ambas salidas 0. El informe del panel mostró 1/4, 0/0 y 1/2. Tras retirar el comprobante en ese perfil pasó a Skills 0/2. Un MCP real de siete herramientas y otro desactivado dieron MCP 1/2. Tras estabilizarse, el tiempo por fotograma al percentil 95 fue de 17,35 ms en esa ejecución.
- `dist/qa-skills/wake/metrics.txt` registró 27/27 detecciones y 0/72 activaciones erróneas frente a 5/27 y 16/72 del detector previo. Son tres voces SAPI instaladas a tres velocidades. No son mediciones con micrófono. Se comprobó por separado la carga de Vosk en la biblioteca instalada. La lectura de inventario con Gemini Live completó dos secciones en 108,27 segundos incluyendo las esperas de la prueba, sin reproducir sonido.
- `dist/qa-skills/recovery-mutations.log` documenta 5/5 mutaciones detectadas en un árbol aislado. Se ejercitaron autenticación, recuento de pruebas funcionales, cancelación por turno, duplicación y cierre. No se envió un encargo real a Codex.
- Objetivo del 90 % de líneas en los módulos nuevos de cuenta y activación por el riesgo de falsos positivos. Coverlet midió 46/50 en AccountSummary y 46/49 en SpanishWake. La complejidad ciclomática máxima reportada por método fue 10 y 20 respectivamente. Se observaron 26/31 líneas en OwnerRecovery y 50/54 en WorkbookRuntime. Las rutas amplias de Conversation y Workbook no tienen cobertura exhaustiva. No se midieron todos los acentos, permisos de otras cuentas, rendimiento bajo carga ni el cierre a mitad de una orden con micrófono real.
