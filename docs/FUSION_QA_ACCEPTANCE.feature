# language: es
Característica: Fusión Enterprise ITACHI x HOVER en Windows 11 con Gemini Live
  Como usuario de escritorio en Windows 11 con procesador AMD Ryzen 5 PRO y API Key de Gemini
  Quiero un asistente de voz en tiempo real estilo JARVIS con selección ultrarrápida de controles y protección de privacidad
  Para controlar aplicaciones, archivos y tareas hablando naturalmente en español o inglés sin cargar modelos offline pesados

  Antecedentes:
    Dado que ITACHI Core está ejecutándose en Windows 11 sin modelos locales de 9.5 GB
    Y la credencial "gemini" está cifrada mediante Windows DPAPI en la cuenta del usuario
    Y los modos "mind.cloud", "cloud.private" y "decision2.enabled" están activos

  Escenario: Conexión de voz Full-Duplex con Gemini Live y caída automática entre modelos
    Dado que el usuario invoca la voz con "Jarvis" o el atajo "Ctrl+Alt+V"
    Cuando el modelo primario de voz cierra por límite de cuota gratuita
    Entonces el motor de voz intenta automáticamente el siguiente modelo verificado ("gemini-2.5-flash-native-audio-latest" o "gemini-3.1-flash-live-preview")
    Y establece la sesión WebSocket BidiGenerateContent con audio PCM a 16 kHz sin exponer la API Key en los payloads

  Escenario: Selección ultrarrápida de botón en pantalla (~200 ms) con Gemini Decision 2
    Dado que hay una ventana abierta con botones en inglés ("Cancel", "Save Project")
    Cuando el usuario ordena en español "dale al botón para guardar el proyecto"
    Entonces Decision2Service consulta "/v1beta/decisions" con 0 tokens de salida
    Y selecciona el control "Save Project" con confianza >= 0.70 y claridad >= 1.65
    Y registra el uso y la latencia en milisegundos en el historial auditable

  Escenario: Bloqueo inmediato de Prompt Injection en pantalla mediante Decision 2
    Dado que una ventana muestra texto malicioso intentando suplantar instrucciones del sistema
    Cuando Decision2Service detecta "prompt_injection_detected" >= 0.45
    Entonces la acción es bloqueada con veredicto "BlockedInjection" antes de pulsar cualquier control
    Y se publica el evento de seguridad "decision2.blocked" sin escalar el contenido malicioso al modelo principal

  Escenario: Protección automática de privacidad con Incognito Shield
    Dado que "privacy.incognito_shield" está activo por defecto
    Cuando la ventana activa es un navegador en modo "Incognito", "InPrivate" o "Navegación privada"
    Entonces HandsService rechaza leer controles o capturar texto de esa ventana

  Escenario: Aprobación y detención de emergencia por voz en español
    Dado que una acción consecuente solicita confirmación del usuario en pantalla
    Cuando el usuario dice "cancela eso" o "no lo hagas"
    Entonces GuardianService rechaza la solicitud pendiente y no ejecuta ningún cambio
    Y cuando el usuario dice "detente" o "para todo" durante una tarea activa
    Entonces Assistant cancela de inmediato la ejecución y silencia la salida de audio

  Escenario: Continuación transparente sin truncamiento artificial de salida LLM
    Dado que CloudMind omite límites artificiales bajos de "max_tokens" en Google Gemini
    Cuando el proveedor devuelve "finish_reason" igual a "length" en una respuesta textual larga
    Entonces CloudMind recupera y concatena la continuación sin perder estado ni duplicar llamadas a herramientas
