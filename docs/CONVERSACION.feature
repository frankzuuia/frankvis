# language: es
Característica: Mensajes y guías bajo control del usuario
  Escenario: Lectura de un chat abierto
    Dado que el encabezado y el editor identifican al mismo contacto
    Cuando pido que lea lo que me respondió
    Entonces se muestran las palabras de las filas entrantes de ese chat
    Y se descarta el audio cuya transcripción añade información

  Escenario: Llega una respuesta en varias burbujas
    Dado que pedí un aviso y hay una última fila verificable
    Cuando aparecen mensajes recibidos después de esa fila
    Entonces se agrupan los mensajes y se avisa una vez
    Y al perder el contacto o la referencia se detiene el seguimiento

  Escenario: Cambio de opinión antes de enviar
    Dado que dicté un borrador sin autorizar el envío
    Cuando pido cambiar una parte
    Entonces se verifica la selección antes de reemplazarla
    Y se conserva el resultado sin enviar
    Cuando pido borrarlo
    Entonces solo se borra ese borrador si sigue intacto

  Escenario: Dictar y enviar en una sola orden
    Dado que el turno actual autoriza explícitamente la entrega
    Cuando el destinatario, la ventana, el editor y el texto coinciden
    Entonces se permite una única entrega
    Y si el resultado es incierto no se repite

  Escenario: Mensaje a un asistente
    Cuando pido transmitir un encargo a la conversación abierta de Codex
    Entonces se consulta el título real del hilo y se utiliza su editor
    Y el encargo por terminal queda como operación independiente

  Escenario: Instalar una guía
    Dado que se mostró su origen y contenido
    Cuando el usuario pide instalar esa versión en un turno posterior
    Entonces se guarda una copia verificable de sus instrucciones en Jarvis
    Y no se ejecuta ningún script

  Escenario: Fórmula de una hoja de cálculo
    Dado que inspeccioné una celda vacía del libro y la hoja activos
    Cuando aplico una fórmula local
    Entonces se vuelven a leer su fórmula y su resultado
    Y un nuevo intento no sobrescribe la celda
