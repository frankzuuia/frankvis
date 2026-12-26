# language: es
Característica: Preparar skills después de una instrucción del propietario

  Escenario: Se muestran varias guías a la vez
    Dado que la búsqueda encontró varias guías
    Cuando Jarvis presenta el lote
    Entonces enumera sus orígenes, requisitos y versiones declaradas
    Y no instala ninguna en ese turno

  Escenario: Pregunta sobre el estado
    Dado que el propietario vio el lote
    Cuando pregunta si las guías ya están instaladas
    Entonces no se autoriza ninguna instalación

  Escenario: Selección de un elemento o del conjunto
    Dado que se presentó una selección vigente en un turno anterior
    Cuando el propietario solicita una o varias de esas guías
    Entonces el modelo identifica solo los elementos elegidos
    Y el lote solo se consume una vez
    Y la solicitud no se traslada a una vista previa posterior

  Escenario: Paquetes disponibles y pendientes
    Cuando se autoriza un lote con herramientas
    Entonces se comprueban las dependencias declaradas en la fuente
    Y se reutilizan los paquetes compatibles disponibles
    Y se guardan por separado las comprobaciones y los requisitos pendientes

  Escenario: Se necesita cuenta o complemento
    Dado que no hay sesión de la aplicación verificada en Jarvis
    Cuando instala las instrucciones de la guía
    Entonces informa de la conexión pendiente sin atribuirse acceso

  Escenario: Recuperación y uso
    Dado que el motor de hojas de cálculo pasó una prueba de exportación
    Cuando Jarvis consulta la instalación en una sesión nueva
    Entonces puede crear un libro local nuevo
    Y vuelve a leer el resultado guardado en la celda calculada

  Escenario: El propietario pide enumerar herramientas y ejemplos por voz
    Dado que hay guías instaladas con comprobaciones anteriores
    Cuando pide el inventario y el funcionamiento de cada herramienta
    Entonces Jarvis comprueba cada plan vigente sin instalar dependencias
    Y muestra el desglose y enumera por voz los resultados solicitados
    Y distingue entre un programa detectado, una prueba funcional y una conexión desconocida
    Y limita los ejemplos confirmados al alcance de la prueba

  Escenario: Un registro dañado no sirve de evidencia
    Dado que una guía instalada tenía un motor comprobado
    Cuando el registro deja de coincidir con el plan de instalación
    Entonces la guía sigue visible sin atribuirle una prueba actual
    Y se conserva el estado de las demás guías

  Escenario: Interrupción tras recibir una respuesta en partes
    Dado que la voz ha entregado fragmentos de una respuesta
    Cuando llega una interrupción o se corta la sesión
    Entonces se conserva el texto recibido en el turno de origen una sola vez
    Y se descartan las lecturas retenidas sin validar
    Y una respuesta tardía no modifica la siguiente conversación

  Escenario: Mantenimiento de Jarvis en su conversación vinculada
    Dado que el propietario pide corregir un fallo o incorporar una función a Jarvis
    Cuando el modelo selecciona la operación de mantenimiento
    Entonces se comprueban el destino local, la rama develop y el hilo de Codex
    Y el encargo conserva la orden original separada del resumen del modelo
    Y el proceso solicita reanudar ese identificador desde la raíz de Jarvis

  Escenario: Se pierde la vinculación o cambia el destino
    Dado que el proyecto tiene una conversación vinculada
    Cuando cambia la huella, la carpeta o la rama, o el hilo ya no está disponible
    Entonces el encargo se rechaza sin recurrir a otro proyecto o conversación
