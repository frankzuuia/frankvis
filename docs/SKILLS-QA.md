# Instalación de skills en Jarvis

## Cómo utilizarla

1. Pide a Jarvis que busque skills sobre un tema concreto. La búsqueda presenta un lote con nombre, fuente y requisitos. Para una guía pública sin descripción, Jarvis también puede solicitar su vista previa.
2. En otro turno, dile cuáles quieres instalar y si quieres incluir sus herramientas. Por ejemplo, «Instala las dos con todo lo que necesiten». La selección expira a los diez minutos, al cerrar Jarvis o al mostrar otra selección.
3. Para revisarlas, di «Enumera mis skills, comprueba las herramientas y dame un ejemplo de cada una». Tanto el inventario como la verificación vuelven a comprobar los planes vigentes sin descargar paquetes. Las guías sin un plan válido siguen visibles, sin acreditar capacidades previas.
4. Con el motor compatible verificado, puedes pedir «Crea un libro con los gastos y suma la columna». El adaptador crea un XLSX nuevo de una hoja con valores y fórmulas locales. No reemplaza archivos existentes.

## Alcance del instalador

El modelo analiza el texto de la guía y propone paquetes con citas de su fuente. Una decisión independiente revisa la instrucción del propietario y el lote presentado. Los comandos no se obtienen de texto libre de las guías. La instalación comprueba los permisos efectivos y reutiliza paquetes locales. Para guías privadas, el análisis del contenido requiere un modelo autorizado para información privada.

- Los paquetes npm se instalan sin scripts mediante el registro de npm. Los paquetes Python se obtienen de PyPI en formato wheel. Se guardan por separado en el directorio de la instalación. El diagnóstico de un paquete confirma su presencia y versión. La disponibilidad de una función concreta requiere un adaptador compatible.
- Para programas de Windows, se comprueba si existe el ejecutable. Cuando la guía aporta un identificador explícito de WinGet, se puede intentar la instalación exacta para el usuario. Los diálogos de permisos, licencias y autenticación pueden quedar pendientes.
- Las herramientas MCP se comparan con los servidores conectados a Jarvis. Las cuentas, los complementos y las sesiones privadas de Codex no se heredan. El nombre de una conexión por sí solo no acredita una sesión funcional.
- Los requisitos detectados por el modelo pueden variar. El programa muestra las verificaciones que efectuó y las limitaciones. Las instrucciones de una guía no habilitan por sí solas ejecución arbitraria de código, ni se ejecutan los scripts de la guía.
- La vista de skills se guarda en `data/skills`. Los informes por versión y paquetes locales se guardan en `data/skill-runtime`. Los nuevos libros van a `data/skill-output`.

## Verificación reproducible

Desde ITACHI en PowerShell, con el proveedor configurado y acceso a los catálogos y registros públicos. Los ensayos utilizan perfiles temporales. La prueba del lote revisa los documentos de las guías y usa una guía de hojas de cálculo local y otra de PDF para la instalación temporal. La conexión en vivo con Office está excluida. No se instalan aplicaciones de Windows durante estos ensayos.

```powershell
$env:JARVIS_MODEL_QA = (Resolve-Path -LiteralPath data).Path
$env:JARVIS_SKILL_SETUP_QA = '1'
$env:JARVIS_SKILL_QA = '1'
$env:JARVIS_PACKAGES_QA = '1'
dotnet test tests/Itachi.Tests -c Release --no-restore --filter "FullyQualifiedName~SkillSetup_|FullyQualifiedName~ChatEvidence_catalog_snapshot" --collect "XPlat Code Coverage" --results-directory dist/qa-skills --logger "trx;LogFileName=verified.trx"
.\scripts\Test-ApplicationMutations.ps1 -Skills
```

El ensayo con Gemini consume cuota y la prueba de paquetes usa red. La exportación de XLSX se verifica leyendo las fórmulas y el resultado numérico en el archivo guardado. Los escenarios de aceptación están en [SKILLS.feature](./SKILLS.feature).

## Evidencia del 26 de diciembre de 2026

- Compilación Release y cinco pruebas aprobadas en `dist/qa-skills/verified.trx`. El lote real de prueba tardó 38,11 segundos y la instalación de paquetes con nueva comprobación duró 4,15 segundos. El tiempo total del ensayo fue de 48,34 segundos. Son mediciones de una ejecución.
- La instalación temporal recuperó decimal.js 10.6.0 y six 1.17.0. El lote temporal permitió crear un XLSX y comprobar que la suma de 11 y 26 devolvió 37. La guía de PDF detectó sus tres bibliotecas de Python e informó de un requisito pendiente de representación.
- En desarrollo se observaron clasificaciones variables de las dependencias por Gemini. Las importaciones con ámbito se contrastan con los paquetes locales. Los requisitos opcionales o sin verificación se comunican por separado de las funciones probadas.
- Se detectaron cinco de cinco mutaciones de validaciones de origen, versiones, nombres, límites de celda y fórmulas en una copia aislada. Registro en `dist/qa-skills/mutations.log`.
- La copia activa de ItachiCore.dll coincide con la compilada y probada. Su huella SHA-256 es `0A651B985A598280AE0F53258130581A6CB6818B8CCC88B17847536443BC323D`. Arranque de prueba sin micrófono con datos aislados, registro íntegro y cierre con código 0. No se instalaron guías ni dependencias en el perfil real.
- En esta revisión quedaron fuera del ensayo la instalación de programas de Windows, el inicio de sesión, el control de Office en vivo y la orden hablada por el propietario. La prueba de interpretación usó texto y el proveedor Gemini real.

| Archivo | Líneas alcanzadas |
| --- | --- |
| SkillDecisions.cs | 70 de 81 |
| SkillLibrary.cs | 96 de 99 |
| SkillRuntime.cs | 136 de 154 |
| SkillSetup.cs | 73 de 78 |
| WorkbookRuntime.cs | 49 de 52 |
| Total del bloque medido | 424 de 464 · 91,4 % |

La medición se limita a estos cinco archivos. Se priorizaron selección, autorización, persistencia, descarga de paquetes, detección de manipulación y comprobación de fórmulas por el riesgo de instalar una dependencia incorrecta o informar éxito sin pruebas. La comprobación final de la sesión del propietario se hará después de su orden de instalación.

## Regresión del inventario por voz

Se requieren las dos guías públicas del incidente y sus planes en el perfil local. Las pruebas leen esos datos y trabajan con copias temporales de las guías y sus registros. La sesión de Gemini Live consume cuota. Recibe la pregunta original como texto y entrega audio y transcripción sin abrir el micrófono ni reproducir el audio. Solo se ejecutan consultas de inventario durante esa sesión.

```powershell
$env:JARVIS_INVENTORY_QA = (Resolve-Path -LiteralPath data).Path
$env:JARVIS_MODEL_QA = $env:JARVIS_INVENTORY_QA
$env:JARVIS_INVENTORY_LIVE_QA = 'gemini-4-live'
$env:JARVIS_LIVE_READING_QA = $env:JARVIS_INVENTORY_LIVE_QA
dotnet test tests/Itachi.Tests -c Release --no-restore --filter "FullyQualifiedName~Desktop_quit_stops_only|FullyQualifiedName~Desktop_exit_binding_is_exact|FullyQualifiedName~ChatEvidence_rejects_unverified|FullyQualifiedName~Inventory_|FullyQualifiedName~ChatEvidence_live_audio|FullyQualifiedName~Desktop_late_transcript|FullyQualifiedName~Cancelled_live_result|FullyQualifiedName~Live_never_switches|FullyQualifiedName~SkillSetup_checks_source|FullyQualifiedName~SkillSetup_validates_new_workbook" --collect "XPlat Code Coverage" --results-directory dist/qa-skills/inventory --logger "trx;LogFileName=voice-inventory.trx" -- DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Include="[ItachiCore]*"
.\scripts\Test-ApplicationMutations.ps1 -Inventory
```

Revisar en el TRX la llamada a la herramienta, la transcripción y las marcas de tiempo. Una respuesta que anuncie funciones ajenas a los ensayos falla la revisión aunque la prueba de conexión pase. El evento local `skills.inspected` registra la operación, el tiempo, cuántas guías se actualizaron, cuántos requisitos se detectaron y cuántas funciones pasaron la prueba. No guarda la orden ni el contenido de las guías. Una guía o un programa detectado no prueba por sí solo que haya una sesión conectada.

### Criterios de aceptación de la corrección

- La pregunta original debe producir una consulta real, renovar los dos registros y enumerar seis requisitos. El ejemplo sobre una sesión sin comprobar se presenta como hipotético. Una respuesta preliminar del proveedor puede terminar antes de recibir la segunda parte del audio.
- La lectura simultánea de un registro durante su reemplazo produjo una guía sin comprobaciones en Windows. La prueba de regresión solicita el mismo registro desde 24 consultas concurrentes y exige una fecha válida en todas. También comprueba que un plan alterado, una cancelación o una guía sin herramientas no acrediten un motor.
- Por el riesgo de atribuir texto privado a otro turno, el objetivo para los métodos de acumulación, entrega, interrupción y persistencia de transcripciones es alcanzar todas sus líneas ejecutables. La medición de líneas se complementa con ocho mutaciones en la vinculación de turnos, la vigencia de las pruebas, el modo de consulta, la lectura y las conexiones no comprobadas.
- La lectura de un inventario por voz se valida por guía. El motor puede proponer un ejemplo para cada guía y se conserva la distinción entre lo hipotético y lo probado. Si la transcripción cambia las cifras o el estado, se descarta ese audio y se solicita una nueva lectura. Si tampoco coincide, queda el informe escrito. El control añade latencia mientras se recibe cada sección.

## Mantenimiento desde un hilo vinculado de Codex

La vinculación es local y privada. Se guarda en `data/codex-project.json` y se contrasta con la huella de la configuración del propietario. Las comprobaciones incluyen la raíz del programa en ejecución, la carpeta de datos, la rama de desarrollo, el hilo activo o sin archivar, su directorio de trabajo y la existencia del historial correspondiente. Un cambio de ruta o de huella detiene el encargo. La instalación vinculada restringe los encargos de programación al destino registrado. Las credenciales y la vinculación quedan fuera del repositorio.

Las órdenes de mantenimiento se enrutan con la herramienta `codex_job`. El modelo explica la tarea a partir de la conversación. La orden literal del propietario se conserva por separado. El programa solicita reanudar el identificador autorizado mediante `codex exec` con el repositorio como directorio de trabajo. Se mantiene la política de aprobación de la instalación. El aviso de finalización indica que existe una respuesta de Codex. El puente no despliega el cambio ni repite la operación del usuario.

Para probar el destino desde el propio hilo vinculado, se usa el registro local en modo lectura y la ayuda del ejecutable. Los casos negativos no envían encargos. La prueba de selección consulta al modelo sin ejecutar su decisión.

```powershell
$env:JARVIS_BOUND_QA = (Resolve-Path -LiteralPath data).Path
$env:JARVIS_MODEL_QA = $env:JARVIS_BOUND_QA
$env:JARVIS_CODEX_CLI_QA = (Get-Command codex.exe).Source
dotnet test tests/Itachi.Tests -c Release --no-restore --filter "FullyQualifiedName~CodexDestination_"
.\scripts\Test-ApplicationMutations.ps1 -Destination
```
