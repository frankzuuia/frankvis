# language: es
Característica: Abrir aplicaciones reales por voz y recordar la última petición
  Escenario: Selección por pronunciación
    Dado que existe un acceso a Ruhavik en el escritorio
    Cuando la transcripción contiene «Abre la aplicación de Ruvik»
    Entonces el modelo puede seleccionar Ruhavik del catálogo de Windows
    Y el permiso se comprueba para el nombre real antes de abrir el acceso
    Y solo se solicita un lanzamiento con los argumentos originales

  Escenario: Inicio verificado en un emulador
    Dado que el acceso identifica un paquete y una instancia de BlueStacks
    Cuando el emulador informa que mostró ese paquete después de la orden
    Entonces se comprueba el proceso y la ventana de la instancia
    Y la pregunta «¿Cuál fue la aplicación que abriste hace rato?» devuelve la aplicación sin abrirla otra vez
    Y «Olvida el contexto» elimina la referencia

  Escenario: Fallo durante el inicio
    Cuando el emulador arranca pero no confirma que mostró la aplicación
    Entonces Jarvis informa que la carga no está verificada
    Y evita reenviar la orden

  Escenario: Accesos ambiguos
    Dado que existen dos destinos distintos con el mismo nombre
    Cuando se pide abrir la aplicación sin distinguirlos
    Entonces se ofrecen las opciones sin iniciar ningún proceso

  Escenario: Llamadas concurrentes y recuperación
    Cuando se repite una llamada a la misma aplicación durante el mismo turno
    Entonces se comparte el resultado aunque la primera ejecución se haya cancelado
    Y un nuevo turno permite una nueva orden

  Escenario: Permiso denegado sobre el nombre real
    Dado que el propietario desactivó el permiso para Ruhavik
    Cuando se solicita «Abre Ruvik»
    Entonces el permiso sigue vigente y no se registra un lanzamiento satisfactorio

  Esquema del escenario: Respuesta del proveedor sin autoridad de ejecución
    Cuando la herramienta recibe <respuesta>
    Entonces se descarta la selección sin abrir nada
    Ejemplos:
      | respuesta                   |
      | un identificador inexistente |
      | una ruta añadida al JSON     |
      | dos llamadas en paralelo     |
      | argumentos truncados         |
      | una instrucción negada       |
