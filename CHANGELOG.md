# Historial de cambios

## Sin publicar

- Publica el receptor de macOS como instalador `.pkg` firmado y notarizado, e
  instala con él la app y el controlador del micrófono virtual.
- Publica el emisor de Windows como un único ejecutable portable; elimina el
  instalador y el actualizador Velopack para limitar la release a un `.pkg` y
  un `.exe`. El emisor solo avisa de nuevas versiones y abre el enlace de
  GitHub Releases; la actualización es manual.
- Comprueba nuevas versiones de Windows al iniciar (si corresponde) y cada 72
  horas, y notifica su disponibilidad sin descargar ni instalar archivos.
- Añade comprobaciones de nuevas versiones en macOS y enlaces para descargar
  actualizaciones desde GitHub Releases.
- Mejora la interfaz del emisor, muestra nombres completos de micrófonos y
  permite reiniciar la captura de audio durante una sesión.
- Añade decodificación de video AV1 en macOS y limita el desbordamiento de los
  contadores de recepción.
- Documenta la instalación, arquitectura y publicación de ambas plataformas.
