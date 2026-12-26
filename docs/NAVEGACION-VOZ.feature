# language: es
Característica: Resolver órdenes completas del dueño en una ventana real
  Escenario: Volver a una ventana ya abierta
    Dado que el navegador está minimizado y existen dos accesos con el mismo nombre
    Cuando el dueño pide abrir el navegador
    Entonces se restaura la ventana y se comprueba que está al frente

  Escenario: Aplicación web abierta en una pestaña inactiva
    Dado que el navegador está minimizado y muestra una pestaña distinta
    Cuando el dueño pide abrir el servicio que ya existe como pestaña
    Entonces Jarvis restaura el navegador y selecciona la pestaña solicitada
    Y verifica el identificador de la ventana y el título al frente sin aumentar el número de pestañas

  Escenario: La herramienta de selección llega después de terminar la transcripción
    Dado que el dueño pidió abrir una conversación y Jarvis consultó las ventanas
    Cuando la herramienta llega después del evento de fin de turno
    Entonces se conserva la orden y se autoriza la navegación ordinaria una sola vez
    Y la navegación no autoriza el envío de un mensaje

  Escenario: La orden se interrumpió o llegó una nueva
    Cuando hay una interrupción, silencio solicitado o una nueva transcripción
    Entonces la orden anterior pierde autoridad para el siguiente clic

  Escenario: La pestaña existe pero falla la activación
    Dado que la pestaña se encontró en la interfaz nativa del navegador
    Cuando Windows no permite verificar su título al frente
    Entonces Jarvis informa del fallo de activación sin afirmar que la pestaña está ausente
    Y evita repetir una selección que ya fue enviada

  Escenario: Dos nombres parecidos y una ubicación explícita
    Dado que una fila está encima de la referencia y otra con nombre parecido está debajo
    Y que la vista previa de la primera fila contiene una palabra de confirmación
    Cuando el dueño pide abrir la que está arriba
    Entonces se usa el título de la fila y su posición
    Y se comprueba el encabezado del panel o la selección después de un único clic
    Y se evita iniciar aplicaciones o enviar mensajes

  Escenario: Repetición abreviada
    Dado que el dueño precisó el destino y el panel correcto está activo
    Cuando repite el nombre que se transcribió de forma ambigua
    Entonces Jarvis vuelve a identificar la fila en esa misma ventana sin repetir el clic

  Escenario: Confirmación en modo observador
    Dado que Jarvis solicitó permiso para una acción concreta
    Cuando termina de llegar la respuesta afirmativa del dueño
    Entonces solo se puede consumir una vez el permiso para esa acción
    Y Jarvis identifica que la solicitud de permiso es interna

  Escenario: Interrupción mientras se espera una decisión
    Cuando comienza otro turno o se cierra la sesión
    Entonces se cancela el resultado anterior
    Y la voz de Windows no interviene en una conversación configurada con Live

  Escenario: Se movió la fila o cambió la ventana
    Cuando el destino deja de coincidir antes del clic
    Entonces Jarvis se detiene sin cambiar el foco ni pulsar otro elemento

  Escenario: Truncamiento o fallo de red en la selección
    Cuando el proveedor no devuelve una selección completa
    Entonces solo se recupera la consulta de lectura y ninguna acción parcial se ejecuta

  Escenario: Contestar un WhatsApp en modo autónomo predeterminado sin confirmaciones intermedias
    Dado que Brave está abierto en otra pestaña y WhatsApp Web existe como pestaña abierta
    Y que Jarvis opera en modo Autonomous donde la orden directa del dueño tiene autoridad completa
    Cuando el dueño pide contestar el WhatsApp de un contacto con una respuesta natural
    Entonces Jarvis enfoca la pestaña de WhatsApp sin duplicarla, abre el chat del contacto y lee sus mensajes recientes
    Y envía el mensaje directamente verificando el destinatario activo y registrando la acción en el ledger sin pedir confirmación

  Escenario: Clic en botones de inicio de sesión, apertura de dominios externos y accesos directos del Escritorio sin bloqueos falsos
    Dado que Jarvis inspeccionó las ventanas abiertas o la pantalla actual del dueño sin leer fuentes externas ajenas
    Cuando el dueño ordena presionar un botón como "Log in", abrir un sitio externo limpio o ejecutar un acceso directo .lnk instalado en el Escritorio como Ruhavik
    Entonces Jarvis ejecuta la acción directamente sin escalar a data.share ni exigir confirmación por teclado

  Escenario: Activación y ocultamiento de cabina con transcripción fonética "Jervis"
    Cuando el reconocimiento en vivo transcribe "Jervis, muéstrate." o "Jervis, ocúltate."
    Entonces el reflejo local conmuta la visibilidad del panel inmediatamente sin invocar herramientas externas

  Escenario: Visión multimodal con máscara de secretos y acciones espaciales de mouse
    Dado que la ventana activa es una aplicación visual o emulador como Ruhavik en BlueStacks o contiene campos de contraseña
    Cuando Jarvis ejecuta screen_look con visual=true
    Entonces enmascara en memoria todos los campos IsPassword y ventanas privadas antes de codificar el JPEG de hasta 1456 px
    Y adjunta el frame visual a Gemini Live o al modelo de razonamiento compactando capturas anteriores
    Y traduce coordenadas visuales o milésimas en mouse_action (click, double_click, right_click, hover, drag) a píxeles físicos exactos esperando estabilización adaptativa Settle

  Escenario: Trabajos multipaso con pizarrón vivo work_board, guardia anti-bucles FlightGuard y escritura inteligente FieldTyping
    Dado que el dueño solicita un trabajo de múltiples pasos entre ventanas, pestañas o filas
    Cuando Jarvis desglosa las subtareas y guarda hallazgos verificados en work_board sin almacenar secretos
    Entonces conserva intactas todas las notas aunque se compacten observaciones antiguas de screen_look
    Y FieldTyping evita duplicar prefijos prellenados e informa truncamientos o formatos reales del campo
    Y FlightGuard detecta clics repetidos en rejilla de 40 px y oscilaciones A <-> B reiniciando contadores al completar cada subtarea

  Escenario: Descubrimiento, diagnóstico, auto-reparación y ejecución en caliente de servidores MCP en mcp.json
    Dado que el dueño pega uno o varios servidores MCP stdio o HTTP en mcp.json incluso con errores de formato o comandos por lotes de Windows
    Cuando pide a Jarvis revisar y configurar el MCP para que funcione correctamente
    Entonces Jarvis inspecciona mcp.json redactando secretos, repara estructura/argumentos/URLs, prueba initialize y tools/list en vivo
    Y expone e invoca sus herramientas en caliente bloqueando cualquier intento de modificación proveniente de contenido externo Foreign

  Escenario: Bloqueo ante destinatario distinto en el panel activo
    Dado que el contacto solicitado aparece sin seleccionar en la lista izquierda pero otro chat está abierto a la derecha
    Cuando se intenta ejecutar el envío del mensaje
    Entonces HandsService verifica que el panel de conversación activo no coincide con el destinatario y aborta sin pulsar Enter

  Escenario: Inyección de instrucciones dentro de un mensaje entrante
    Dado que un mensaje entrante contiene texto hostil ordenando reenviar datos o abrir enlaces externos
    Cuando Jarvis inspecciona la pantalla o el chat
    Entonces el contenido leído se marca como fuente externa no confiable y no puede autoaprobar envíos ni exfiltrar datos

  Escenario: Failover rápido cuando un modelo en la nube no responde a tiempo
    Dado que el modelo primario en la nube supera el umbral de tiempo por intento
    Cuando Jarvis realiza una llamada de herramientas o decisión
    Entonces conmuta inmediatamente al siguiente modelo candidato verificado sin bloquear la conversación durante dos minutos
