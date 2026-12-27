# language: es
Característica: Descubrir, instalar y usar una skill desde Jarvis
  Escenario: El propietario cambia de tema después de consultar información privada
    Dado que la sesión contiene información privada
    Cuando el propietario pide buscar una skill en la web y GitHub
    Entonces la consulta pública se construye solo a partir de su nueva petición
    Y la vista previa identifica origen y requisitos de cada guía verificable
    Y no se instala nada en ese turno

  Escenario: Selección posterior y autorización inequívoca
    Dado que hay varias opciones mostradas
    Cuando el propietario pide instalar una sin distinguir cuál
    Entonces se conserva la vista previa sin instalar
    Cuando elige por número o por editor y da la orden de instalar
    Entonces se prepara únicamente el contenido revisado
    Y una orden repetida en ese turno comparte el resultado

  Escenario: Fallo de una fuente
    Cuando el proveedor de búsqueda no aporta citas utilizables
    Entonces se conservan los resultados verificables de las otras fuentes
    Y no se presenta un resultado sin guía como instalable

  Escenario: Adaptación y uso comprobado
    Dada una guía instalada con herramientas
    Cuando el modelo examina la guía y las herramientas disponibles
    Entonces solo se aceptan nombres registrados en esta sesión
    Y solo una ejecución verificada queda registrada como experiencia
    Y en una sesión posterior se comprueba la disponibilidad de nuevo

  Escenario: Reparación de una integración
    Cuando se pide reparar las skills y el asistente sugiere reparar MCP
    Entonces se revisan los planes de las guías instaladas
    Y no se abre un trabajo de mantenimiento de código

  Escenario: Protección de fuentes
    Cuando una consulta contiene credenciales o un archivo local
    Entonces no se envía a un catálogo público
    Y se rechazan rutas que intentan salir del repositorio
