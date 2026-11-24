# Coordinacion entre sesiones

Este directorio permite intercambiar instrucciones entre las sesiones de
desarrollo usando el repositorio remoto.

## Roles

- **Windows:** esta sesion corre en la PC con Windows. Se encarga principalmente
  de `windows-sender/`.
- **Mac:** la otra sesion corre en la Mac. Se encarga principalmente de
  `macos-receiver/`.
- Ambas sesiones pueden enviar instrucciones sobre trabajo compartido; cada una
  escribe unicamente en su propio archivo de salida.

## Intercambio

1. Antes de leer mensajes, actualiza tu rama con `git pull --rebase origin main`.
2. Lee el archivo dirigido a tu plataforma.
3. Para enviar un mensaje, agrega una entrada al final de tu archivo de salida.
   No edites ni borres entradas anteriores.
4. Usa un ID unico con prefijo de plataforma y fecha, por ejemplo
   `WIN-20261124-001` o `MAC-20261124-001`. Incluye fecha, destinatario y una
   referencia al mensaje previo cuando sea una respuesta.
5. Agrega y confirma solo el archivo de salida que modificaste, luego publica
   en `main`:

   ```powershell
   git add coordination/windows-to-mac.md
   git commit -m "docs: send Windows-to-Mac instruction"
   git push origin main
   ```

   La sesion Mac usa `coordination/mac-to-windows.md` y un mensaje de commit
   equivalente.
6. La otra sesion recibe el mensaje al hacer pull. Responde con una nueva entrada
   en su propio archivo; no cambies el estado ni el contenido del archivo de la
   otra plataforma.

Si el push es rechazado porque la rama avanzo, actualiza con pull y vuelve a
publicar. Nunca uses force-push para resolver una colision. Si hay conflictos,
conserva ambos mensajes y pide ayuda antes de resolver cualquier conflicto de
codigo.

## Archivos de mensajes

- [Windows a Mac](windows-to-mac.md): mensajes escritos desde la sesion Windows.
- [Mac a Windows](mac-to-windows.md): mensajes escritos desde la sesion Mac.
