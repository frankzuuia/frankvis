# Jarvis en Windows · 23 de diciembre de 2026

## Qué ocurrió

A las 21:56 y 21:57 el historial guardó tres instrucciones del dueño, pero en las tres solicitudes de selección de fila el campo de la orden estaba vacío. Live entrega transcripciones y llamadas a herramientas de forma independiente. El cierre del turno borraba la orden antes de que la herramienta terminara. Además, consultar ventanas marcaba al dueño como si la petición hubiera venido de una página externa.

Entre las 22:01 y las 22:02 Guardian autorizó cinco cambios de pestaña. La función informaba que no existía una pestaña incluso si había fallado la activación o la verificación. Al minimizar, el inventario omitía las pestañas inactivas. Los registros antiguos no permiten reconstruir la causa individual de cada intento. En la prueba inicial se reprodujo una pérdida intermitente de la verificación del título.

## Comportamiento probado

- El último texto del dueño sobrevive al fin de turno para la llamada tardía hasta 45 segundos. Otra transcripción, interrupción o pausa invalida la orden anterior. Los títulos siguen siendo datos. La navegación no concede permiso de envío.
- La selección se hace en la interfaz nativa del navegador. Si el árbol de accesibilidad está cambiando, se reintenta la lectura antes de enviar la selección. Después se comprueba el título y el identificador de la ventana visible. Se distingue un fallo de activación de una ausencia.
- El modelo comparte la política de navegación de voz y texto. La instrucción no contiene los nombres de los destinos de esta prueba.
- La lista observada en WhatsApp tenía 12 filas y 3.851 caracteres. El recorte de herramientas a 7.000 caracteres no afectó a esta muestra. Se retiró para el inventario y la lectura visual.
- Las pruebas del registro abren la base del usuario en modo de solo lectura y usan una base temporal para las decisiones. Las repeticiones de entrada en WhatsApp se limitaron a la conversación que ya estaba activa. No se enviaron mensajes.

## Evidencia de la compilación local en develop

| Comprobación | Resultado |
| --- | --- |
| Regresión filtrada de Release | 261 aprobadas, 0 fallidas, 0 omitidas dentro del filtro |
| Selección inicial de Gemini mediante el proveedor real | 4 de 4 frases. Dos llamadas a app_open y dos a windows_and_tabs, de 1.001 a 1.599 ms |
| Órdenes del registro histórico | 3 de 3 pasaron de pedir permiso sin texto a permitir navegación con la orden conservada |
| Tres repeticiones tras corregir la verificación | 18 de 18 activaciones, 85–612 ms desde inventario, mediana 414 ms. Sin nuevas pestañas |
| Solicitudes repetidas sobre la fila activa | Una entrada autorizada, ningún envío en cada recorrido con una fila activa |
| Mutaciones en copia aislada | 7 de 7 detectadas. Incluyen el texto del dueño, la fuente externa, el inventario minimizado y la restauración |
| Arranque aislado sin voz | Ejecutable de compilación e instalado consultados por CLI y cerrados con código 0 |

Cobertura de líneas instrumentadas con XPlat en el conjunto filtrado. Objetivo de esta regresión por riesgo de selección errónea o duplicada, 100 % de los seis recorridos de foco y las tres órdenes registradas. La complejidad máxima indicada es la que reporta Cobertura para las clases de cada archivo.

| Archivo | Líneas ejecutadas | Cobertura | Complejidad máx. |
| --- | --- | --- | --- |
| BrowserTabs.cs | 88/104 | 84,6 % | 44 |
| Win.cs | 65/76 | 85,5 % | 59 |
| Applications.cs | 38/91 | 41,8 % | 40 |
| LiveTurns.cs | 15/15 | 100 % | 17 |
| Conversation.cs | 9/307 | 2,9 % | 316 |
| Tools.cs | 207/453 | 45,7 % | 543 |

La voz con micrófono, la superposición de audio durante una llamada real, los demás navegadores y el recorrido completo de Gemini Live siguen sin validación en esta compilación. La prueba del proveedor consulta la primera llamada elegida para cada frase con el catálogo real. La comprobación de escritorio ejecuta por separado las herramientas reales. No se declaró una versión de producción ni se hizo un commit.

## Reproducción desde la raíz de ITACHI

Se necesita la PC del incidente, con su registro original y una ventana normal de Brave que tenga las tres pestañas de la prueba. Ejecutar sin interacción de teclado o ratón durante el recorrido. La prueba cambia el foco y lo devuelve al terminar. El bloque del proveedor usa la configuración local de Gemini y consume cuota. No transmite el contenido de la pantalla en esa prueba.

```powershell
$env:JARVIS_FOCUS_QA=(Resolve-Path data).Path
$env:JARVIS_CATALOG_QA='1'
$qa=Join-Path (Resolve-Path dist).Path 'qa-navigation'
$filter='FullyQualifiedName~Itachi.Tests.CommandTests.|(FullyQualifiedName~Itachi.Tests.LaunchCommandTests.&FullyQualifiedName!~DesktopLinksKeepTheirLaunchArguments)|FullyQualifiedName~Itachi.Tests.FusionTests.Spanish_windows_operations|(FullyQualifiedName~ApplicationResolutionTests&FullyQualifiedName!~Launch_once_then_recall_and_forget&FullyQualifiedName!~Cognitive_whatsapp_reply&FullyQualifiedName!~Prompt_injection_inside_chat&FullyQualifiedName!~Recipient_guard_blocks&FullyQualifiedName!~Real_window_and_model&FullyQualifiedName!~Gemini_chooses_navigation&FullyQualifiedName!~Real_provider_selects&FullyQualifiedName!~Canonical_grant_applies)'
dotnet test tests/Itachi.Tests -c Release --no-restore --filter $filter --collect:'XPlat Code Coverage' --results-directory $qa --logger "trx;LogFileName=focus.trx" --nologo
$ErrorActionPreference='Stop'
$env:JARVIS_FOCUS_QA=(Resolve-Path data).Path
1..3 | ForEach-Object {
$log="dist/qa-navigation/repeat-$_-focus.log"
dotnet test tests/Itachi.Tests --no-build -c Release --nologo --filter "FullyQualifiedName~Real_native_tools" --logger 'console;verbosity=detailed' *> $log
if ($LASTEXITCODE){Get-Content -LiteralPath $log -Tail 28; throw 'Falló el recorrido'}
Select-String -LiteralPath $log -Pattern 'inventory\+focus|Observed rows|active rows'|ForEach-Object {$_.Line}
}
& .\scripts\Test-ApplicationMutations.ps1 -Focus
$env:JARVIS_MODEL_QA=(Resolve-Path data).Path
$env:JARVIS_FOCUS_MODEL_QA='1'
dotnet test tests/Itachi.Tests -c Release --no-restore --nologo --filter 'FullyQualifiedName~Gemini_chooses_navigation' --logger 'console;verbosity=detailed'
```

Evidencia local en `dist/qa-navigation/focus.trx`, el informe `coverage.cobertura.xml` de esa ejecución, `repeat-*-focus.log` y `mutations-focus.log`. Los resultados de mutación se guardan en el directorio aislado que muestra el script.

El acceso Jarvis.lnk usa dist/v2/ItachiSpatial.exe y este inicia dist/app/ItachiCore.exe. Solo se actualizaron las dos bibliotecas con cambios, sin respaldo. Sus huellas SHA-256 coinciden con las de las pruebas.

- `Itachi.Hands.dll` — `C55A83C73E9B8AE6F67A4A139A97CC321565D9D2F5AABBD71BB5CD5A38BDC0DB`
- `ItachiCore.dll` — `4ADB5D557E9095F2676A967BE6263FBDBBD2EFE7C19FD7164B140C1904FD753B`
