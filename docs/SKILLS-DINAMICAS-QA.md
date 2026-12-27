# Verificación de skills dinámicas

La búsqueda local examina las guías de este equipo. La búsqueda web usa skills.sh, GitHub y, si hay citas disponibles, fuentes públicas de búsqueda. GitHub también acepta un repositorio concreto. La vista previa conserva durante diez minutos las guías y requisitos revisados en el servicio. Una búsqueda nueva sustituye a la anterior. Para elegir se admite el número o el editor cuando permite distinguir una sola guía. Reiniciar antes de instalar descarta la selección pendiente.

El instalador guarda el texto y su comprobante en el perfil local. El modelo propone dependencias respaldadas por el documento y herramientas del registro de la sesión. Los paquetes compatibles se preparan con los gestores disponibles. Una guía externa no puede ejecutar scripts de instalación, crear una cuenta autenticada ni inventar un conector. La adaptación conserva identificadores. Solo se aprende un uso cuando la herramienta devuelve una ejecución verificada en el mismo turno. El registro de aprendizaje guarda el identificador de herramienta y la huella del plan, sin los argumentos del trabajo.

## Reproducción en Windows

Se necesita el entorno de desarrollo del proyecto con .NET 10, el perfil local de QA con inventario, el proveedor de lenguaje y Codex configurados y acceso a internet. Las pruebas usan perfiles temporales y leen la configuración del proveedor. No se publican encargos ni se modifica el libro del usuario.

```powershell
$env:JARVIS_PACKAGES_QA='yes'
$env:JARVIS_INVENTORY_QA=(Resolve-Path data).Path
$env:JARVIS_MODEL_QA=$env:JARVIS_INVENTORY_QA
$env:JARVIS_BOUND_QA=$env:JARVIS_INVENTORY_QA
$env:JARVIS_CODEX_CLI_QA=(Get-Command codex.exe).Source
$env:ITACHI_MODELS=(Resolve-Path models).Path
$filter='FullyQualifiedName~SkillSetup_checks|FullyQualifiedName~SkillSetup_validates|FullyQualifiedName~SkillSetup_real_package|FullyQualifiedName~Recovery_maintenance|FullyQualifiedName~Inventory_interrupt|FullyQualifiedName~Inventory_transcript|FullyQualifiedName~Adaptive_|FullyQualifiedName~Recovery_install_after_restart|FullyQualifiedName~CodexDestination_|FullyQualifiedName~Inventory_real_receipts|FullyQualifiedName~Recovery_session_requires|FullyQualifiedName~Recovery_real_accounts|FullyQualifiedName~Recovery_owner|FullyQualifiedName~Inventory_spoken'
dotnet test tests/Itachi.Tests -c Release --no-restore --filter $filter --nologo --logger 'trx;LogFileName=skills-release.trx' --results-directory dist/qa-skills/skills-release --collect 'XPlat Code Coverage' *> dist/qa-skills/skills-release.log
pwsh -NoProfile -File scripts/Test-ApplicationMutations.ps1 -Adaptive
pwsh -NoProfile -File scripts/Test-JarvisPanel.ps1 -Installed
```

## Evidencia local

Los informes TRX y Cobertura quedan bajo `dist/qa-skills/skills-release`. En ejecuciones anteriores se encontró un fallo de recuperación ante la espera agotada de búsqueda, además de confusiones entre instalar, usar y reparar. La versión medida separa las fuentes, preserva la selección y comprueba el propósito antes de ejecutar.

- Ejecución Release del 26 de diciembre de 2026 con .NET 10 en Windows. 23 pruebas superadas, 0 fallos y 0 omitidas en 95 s de tiempo de prueba. El recorrido de búsqueda, autorización y comprobación de origen duró 33,26 s. El de creación de un libro temporal y recuperación de la ruta en otra sesión duró 8,87 s. La reparación de skills, 6,80 s. Son mediciones de casos completos y dependen de la red.
- Se verificaron el catálogo público, GitHub, el proveedor real, selección por editor, orden negada, rechazo de ambigüedad, acceso a la guía, clasificación de operaciones, aislamiento de Codex, comprobación de paquetes npm y PyPI y persistencia de una ejecución verificada. No se enviaron mensajes ni órdenes de modificación. La entrada en estas pruebas fue texto, sin micrófono.
- La meta de líneas para descubrimiento y adaptación es 80 % por la superficie de entrada externa. Las decisiones de autorización y ejecución requieren casos explícitos además del porcentaje. Cobertura de líneas y complejidad ciclomática máxima por método según Coverlet en este filtro, sin extrapolar al resto del producto.

| Archivo | Líneas cubiertas | Porcentaje | Complejidad máxima |
| --- | --- | --- | --- |
| SkillDiscovery | 86/103 | 83,5 % | 48 |
| SkillBindings | 79/83 | 95,2 % | 42 |
| SkillDecisions | 153/171 | 89,5 % | 58 |
| SkillRuntime | 142/166 | 85,5 % | 74 |
| SkillSetup | 129/145 | 89,0 % | 50 |
| ConversationTools | 222/260 | 85,4 % | 134 |
| SkillLibrary | 59/101 | 58,4 % | 24 |
| OwnerRecovery | 29/37 | 78,4 % | 94 |
| InlineSearch | 20/71 | 28,2 % | 56 |

- El informe local `dist/qa-skills/skills-release-mutations.log` registra 5/5 mutaciones detectadas. Se quitaron individualmente validaciones de recorrido de rutas, secretos, puertos, HTTPS y parámetros de URL.
- Quedan fuera de esta medición la transcripción real del micrófono, el alta de cuentas, la instalación global mediante Windows Package Manager y la disponibilidad futura de sitios. Un paquete presente no acredita que exista una herramienta ejecutable para cualquier tarea.
