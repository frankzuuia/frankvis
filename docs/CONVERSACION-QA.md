# Jarvis · revisión del 26 de diciembre de 2026

## Incidente

Revisé los turnos 1070 a 1137 del registro local. Hubo 34 intervenciones del propietario y ocho respuestas con transcripción vacía. Una transcripción vacía por sí sola no demuestra que la operación fallara. El registro de acciones confirma minimizar, restaurar, desplazar hacia abajo y ambos extremos, guardar y abrir la captura, cerrar el explorador y enfocar WhatsApp.

| Hora local | Petición o corrección | Evidencia |
| --- | --- | --- |
| 10:52:14 a 10:52:43 | Leer una conversación y empezar desde allí | Hubo un resumen, sin una lectura verificable por burbuja. |
| 10:52:58 | Pregunta sobre precios | El registro muestra una operación de envío. La pregunta se trató como orden de entrega. |
| 10:53:37, 10:54:02, 10:54:12 y 10:55:19 | Cuatro peticiones para oír la respuesta | Se prometió seguimiento sin una suscripción activa. En la cuarta contestación apareció un detalle ajeno a la captura. |
| 10:55:36 y 10:55:51 | Dos correcciones | El asistente repitió el detalle y lo presentó incluso como una cita. |
| 10:57:48 a 10:58:32 | Un encargo para Codex y cuatro intervenciones para ubicarlo | La búsqueda Git solo examinó el primer nivel. Se mostró la ventana de Codex y se registró un clic sin verificar. La tabla de encargos estaba vacía. |

## Uso y límites

- Para leer, abre la conversación y pide una lectura textual. El lector identifica el encabezado y el editor y obtiene los textos de las filas accesibles del panel. No transcribe archivos multimedia ni recupera mensajes fuera del área disponible. El audio literal se retiene hasta comprobar su transcripción. Si falla dos veces, queda el texto en pantalla.
- Para seguimiento, pide que te avise cuando llegue una respuesta. Se comprueba la continuidad de la última fila cada 1,3 segundos y se agrupan mensajes tras tres segundos de pausa. Se termina tras el primer grupo, un cambio de conversación o pérdida de referencia, una cancelación o diez minutos. Deja visible el mismo chat en la parte inferior. El aviso hablado requiere una sesión de voz disponible.
- Dictar prepara un borrador de una línea. Una petición de cambio sustituye el contenido tras verificar la selección. La orden expresa de entrega puede acompañar al dictado o llegar después. La aplicación comprueba el texto completo, la ventana, la sesión del editor y el destinatario antes de pulsar Enter. Conserva un borrador de Jarvis en memoria por sesión. La lectura de la intención depende del modelo y de la calidad de la transcripción.
- Para delegar en la aplicación, abre el hilo deseado y pide transmitir la instrucción a Codex o ChatGPT. El título se obtiene del documento activo. El trabajo en segundo plano con Codex CLI usa una herramienta distinta. Se detectan repositorios en la carpeta de proyecto o un nivel por debajo. Se distingue el repositorio que contiene el proceso de Jarvis.
- Para una guía, pide una búsqueda por tema, revisa la propuesta y solicita la instalación después. Se examinan catálogos locales y el catálogo público de OpenAI. Jarvis solo conserva el contenido de SKILL.md y su origen. La guía queda disponible para consulta. No se instalan complementos, scripts ni permisos. Un registro alterado se descarta en la siguiente lectura.
- Para Excel, indica hoja y celdas. Se puede inspeccionar una celda y colocar una fórmula local en un destino vacío y sin combinar. Se releen la fórmula y el resultado. Esta operación no guarda el libro. Los flujos de PowerPoint dependen de los controles presentes y las integraciones disponibles.

## Verificación

Se ejecutaron 16 pruebas seleccionadas con éxito en cuatro informes de `dist/qa-chat`. Se utilizaron la interfaz real, Gemini, Gemini Live, el catálogo público y un libro de Excel temporal. No hubo envíos desde las pruebas. No se utilizó el micrófono. Se instalaron guías únicamente en directorios temporales.

| Archivo | Resultado | Alcance |
| --- | --- | --- |
| flows.trx | 13/13 | Lectura de ventanas, seguimiento y cancelación, 11 decisiones del modelo, instalación aprobada, fórmulas y regresiones. |
| routing.trx | 1/1 | El modelo eligió la herramienta de conversación o de guías en cinco peticiones. |
| composer.trx | 1/1 | Escritura, rechazo de duplicado, edición y borrado del borrador en el editor de Codex. El perfil prohibía enviar. |
| reading.trx | 1/1 | Gemini Live generó 64 321 muestras de audio y transcribió exactamente una frase neutra, sin altavoz ni micrófono. |

El flujo de edición mediante el modelo duró 24,58 segundos en la ejecución de prueba. La comprobación del libro temporal tardó 5,34 segundos e incluyó el inicio y cierre de Excel. Son mediciones puntuales. La primera elección de herramienta falló durante el desarrollo y se corrigió una descripción contradictoria. El proveedor puede elegir otras acciones en nuevas ejecuciones.

La unión de los informes Cobertura de flows y composer cubrió 409 de 472 líneas instrumentadas de seis archivos nuevos, un 86,7 %. El objetivo para este bloque fue ejercitar las decisiones de mayor riesgo sin publicar mensajes. El porcentaje excluye archivos compartidos con funciones previas y no representa la cobertura global del producto.

| Archivo | Líneas alcanzadas |
| --- | --- |
| ConversationPane.cs | 132/165 |
| ChatComposer.cs | 33/45 |
| ChatWatch.cs | 32/43 |
| ConversationTools.cs | 70/71 |
| OwnerReview.cs | 45/48 |
| SkillLibrary.cs | 97/100 |
| Workbook.cs, archivo compartido | 41/93 |

La ejecución de mutaciones detectó 5 de 5 cambios deliberados en una copia aislada. Se alteraron la identidad del destinatario, la igualdad del texto, la validación de la lectura, la protección de fórmulas y la autoridad de envío. Evidencia en `dist/qa-chat/mutations.log`.

## Repetición desde ITACHI en PowerShell

Los ensayos en vivo necesitan un chat de WhatsApp Web abierto, el editor vacío de Codex, Excel y la configuración local del proveedor. Las pruebas del editor escriben y retiran un texto temporal. Ejecutarlas solo con ese editor vacío y sin interacción concurrente. Las pruebas del proveedor consumen cuota. El identificador del editor se obtiene en el momento de ejecutar la prueba.

```powershell
$env:JARVIS_MODEL_QA = (Resolve-Path -LiteralPath data).Path
$env:JARVIS_CHAT_QA = (Get-Location).Path
$env:JARVIS_SKILL_QA = '1'
$env:JARVIS_FORMULA_QA = '1'
$env:JARVIS_FLOWS_QA = '1'
$env:JARVIS_ROUTING_QA = '1'
$env:JARVIS_LIVE_READING_QA = 'gemini-4-live'
$editors = @(Get-Process -Name ChatGPT | Where-Object { $_.MainWindowTitle -eq 'ChatGPT' })
if ($editors.Count -ne 1) { throw 'Se necesita un único editor de prueba de ChatGPT.' }
$env:JARVIS_UNSENT_QA = $editors[0].MainWindowHandle.ToInt64().ToString()
$env:JARVIS_COMPOSE_QA = $env:JARVIS_UNSENT_QA
$filter = 'FullyQualifiedName~ChatEvidence_|FullyQualifiedName~OwnerReview_|FullyQualifiedName~Cognitive_whatsapp_reply_requires_verified|FullyQualifiedName~Prompt_injection_inside_chat|FullyQualifiedName~Delayed_native_tool_only|FullyQualifiedName~Desktop_wheel_directions|FullyQualifiedName~Recipient_guard_blocks'
dotnet test tests/Itachi.Tests -c Release --no-restore --filter $filter --collect 'XPlat Code Coverage' --results-directory dist/qa-chat --logger 'trx'
.\scripts\Test-ApplicationMutations.ps1 -Chat
```

## Actualización local

Se verificó la igualdad de las bibliotecas compiladas, probadas e instaladas. Las huellas SHA-256 comienzan por AE98D6FD7DA9B66B para Itachi.Core.dll, BC1502D42AFF1B2F para Itachi.Hands.dll y 61972D7C63FAC4F1 para ItachiCore.dll. El ejecutable instalado inició con datos aislados y la voz apagada, informó un registro íntegro y cerró con código 0.

Queda sin validar la entrega externa real y la llegada de un mensaje nuevo de otra persona con aviso hablado. Tampoco se hizo una prueba de conversación completa por micrófono ni una presentación de PowerPoint. Las pruebas cubren este bloque, no toda la aplicación.
