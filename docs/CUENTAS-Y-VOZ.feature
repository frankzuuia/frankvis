# language: es
Característica: Información y acciones verificables de Jarvis
  Escenario: Cuentas se actualiza sin volver a abrir el panel
    Dado que el servicio está conectado al panel y existe una sesión de ChatGPT en Codex
    Y no se han vinculado GitHub, Calendario ni Drive en Jarvis
    Cuando se abre Cuentas con dos guías y un solo comprobante de función probada
    Entonces aparecen las cuatro cuentas con una conectada y Skills 1/2
    Y si se invalida el comprobante en el perfil de prueba aparece Skills 0/2 al refrescar

  Escenario: Un MCP configurado no implica conexión
    Dado un servidor configurado sin sesión activa
    Cuando se consulta el panel
    Entonces solo aumenta el denominador de MCP y no se cuentan las herramientas individuales

  Escenario: Reinstalación tras reiniciar
    Dado que dos guías instaladas conservan sus planes verificados
    Cuando el propietario pide preparar ambas con sus dependencias
    Entonces se registra una sola instalación aunque el modelo también proponga listar
    Y repetir el informe no vuelve a ejecutar la instalación ni las comprobaciones

  Escenario: Mantenimiento sin destino válido
    Cuando el propietario pide una reparación y falta la vinculación del hilo
    Entonces no se abre otro proyecto ni se crea un trabajo
    Y consultar el estado devuelve el resultado de Codex sin activar las skills

  Escenario: Libro nuevo sin plantilla
    Cuando el propietario pide un libro vacío sin dar un nombre de hoja
    Entonces el XLSX contiene una hoja sin valores, fórmulas ni encabezados inventados
    Y solo se confirma su apertura tras comprobar la ruta del libro en primer plano

  Escenario: Borrado selectivo
    Dado que se inspeccionaron las celdas del libro activo
    Cuando una celda cambia antes de borrar
    Entonces la operación se rechaza en su totalidad
    Y con el destino verificado se borra solo el contenido indicado y se conserva el formato

  Escenario: Mostrar lo pedido sin duplicar ventanas
    Dado que la carpeta, el programa o el libro solicitado ya está abierto
    Cuando el propietario pide abrirlo aunque esté minimizado
    Entonces se restaura el destino y se verifica el proceso y la ventana en primer plano
    Y una ventana nueva sin relación o un libro de otra ruta no cuentan como éxito

  Escenario: Cambiar entre destinos del navegador
    Dado que la pestaña solicitada está detrás de otra en una ventana minimizada
    Cuando se pide mostrarla desde la herramienta de aplicaciones o de ventanas
    Entonces la pestaña elegida queda activa sin crear otra
    Y una orden posterior de pestaña nueva se comprueba con la barra de pestañas del navegador

  Escenario: Cancelación y destinos no comprobados
    Cuando se cancela antes de abrir o no coincide la identidad del destino
    Entonces no se registra una apertura verificada ni se reutiliza una ventana ajena
    Y una URL con otro dominio, puerto, ruta, consulta o fragmento no acredita la página pedida

  Escenario: Activación, lectura y cierre
    Cuando se pronuncia el nombre en español con distintas velocidades
    Entonces se registra la detección local sin almacenar la grabación
    Y una lectura cortada solo continúa desde un prefijo exacto
    Y una orden de salida válida cierra Jarvis incluso si se interrumpe la respuesta
    Y Windows permanece encendido
