<p align="center">
  <img src="Assets/icon.png" width="112" alt="Icono de ElToque Dólar" />
</p>

<h1 align="center">ElToque Dólar</h1>

<p align="center">App de bandeja del sistema para Windows que muestra el precio del dólar y del euro de <a href="https://eltoque.com/">elTOQUE</a> al pasar el cursor sobre su icono.</p>

---

Vive en la zona de notificación de Windows (junto al volumen, la red y el icono de expulsar USB). No abre ventanas ni consola.

Al pasar el cursor por el icono:

```text
Dólar elTOQUE: 970.00 CUP
Euro: 1,010.00 CUP
Actualizado: 10:59 · 25 dic (La Habana)
```

Si falla la conexión mantiene el último precio bueno y añade `Sin conexión. Reintentando…`.

## Características

- **Tooltip al pasar el cursor** con dólar (USD), euro (EUR) y hora/fecha de la tasa que reporta la API (hora de La Habana).
- **Clic izquierdo**: globo con el detalle.
- **Clic derecho**:
  - `Actualizar ahora`
  - `Copiar precio del dólar`
  - `Abrir elTOQUE en el navegador`
  - `Iniciar con Windows` (registra el ejecutable actual en `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`)
  - `Salir`
- Consulta la API al arrancar y luego cada **60 segundos**. Si falla, reintenta a los **15 segundos** (o lo que indique `Retry-After` en un 429, con máximo de 15 minutos).
- Una sola instancia (mutex); si se abre dos veces, la segunda se cierra.
- Escrito en **C# / .NET 10 WinForms** usando el `NotifyIcon` nativo. Sin paquetes NuGet ni dependencias externas.
- Uso aproximado: ~55 MB de RAM; la carpeta publicada pesa menos de 1 MB.

> Si el icono aparece dentro del desplegable **`^`** de la barra de tareas, arrástralo fuera para fijarlo junto al audio y la red.

## Requisitos

- Windows 10 u 11.
- [.NET 10 SDK](https://dotnet.microsoft.com/download) para compilar, o .NET 10 Desktop Runtime para ejecutar una publicación ya hecha.

## Ejecutar desde el código

```powershell
git clone https://github.com/TU-USUARIO/ElToqueDolar.git
cd ElToqueDolar

# Crea tu .env con la clave de la API (no se versiona)
Copy-Item .env.example .env
notepad .env

dotnet run
```

El `.env` debe contener:

```env
ELTOQUE_API_KEY=tu_clave_de_eltoque
# Opcional:
# ELTOQUE_API_URL=https://tasas.eltoque.com/v2/tasas
```

## Publicar

```powershell
# Depende del .NET 10 instalado en el equipo
dotnet publish ElToqueDolar.csproj -c Release -o publish
.\publish\ElToqueDolar.exe
```

Si existe un `.env` en la raíz del repo, se copia automáticamente junto al ejecutable. Si publicas en otra PC sin `.env`, crea uno al lado del `.exe` o define `ELTOQUE_API_KEY` como variable de entorno.

Para un único `.exe` autocontenido (no requiere .NET en la PC de destino; al publicar descarga el runtime pack):

```powershell
dotnet publish ElToqueDolar.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish-selfcontained
```

## Configuración

La clave se busca en este orden:

1. Variable de entorno real `ELTOQUE_API_KEY` (y opcionalmente `ELTOQUE_API_URL`).
2. Archivo `.env` junto al ejecutable.
3. `.env` en el directorio actual o en alguna carpeta padre.
4. Variable `ELTOQUE_ENV_FILE` con una ruta explícita a un `.env`.

Del `.env` solo se leen `ELTOQUE_API_KEY` y `ELTOQUE_API_URL`; las variables de entorno reales siempre tienen prioridad.

## Cómo funciona con la API de elTOQUE

- `GET https://tasas.eltoque.com/v2/tasas` con `Authorization: Bearer <ELTOQUE_API_KEY>` y `Accept: application/json`.
- Del arreglo `tasas` se toma el objeto con `moneda == "USD"` y, si existe, `moneda == "EUR"`, usando su campo numérico `valor` (la API entrega una sola tasa por moneda, no compra/venta separados).
- Se muestran `fecha`, `hora` y `zona_horaria` de la respuesta. La app no convierte zonas horarias: muestra la hora que reporta la API (La Habana).
- Errores: 401/422 se informa como clave rechazada; 429 como límite de consultas (respeta `Retry-After`); otros como error HTTP; timeout de 10 s.
- Si una consulta falla y ya había un valor válido, se conserva y se marca como dato anterior.

## Estructura

```text
ElToqueDolar/
├─ ElToqueDolar.csproj        Proyecto WinForms (net10.0-windows, sin paquetes NuGet)
├─ Program.cs                 Punto de entrada + instancia única (mutex)
├─ TrayAppContext.cs          NotifyIcon, tooltip, menú, temporizador, autostart
├─ ElToqueClient.cs           Cliente HTTP de la API + último dato bueno
├─ Config.cs                  Lectura de .env / variables de entorno
├─ Log.cs                     Registro en %LOCALAPPDATA%\ElToqueDolar\tray.log
├─ app.manifest               asInvoker + compatibilidad Windows 10/11
├─ Assets/
│  ├─ dolar.ico               Icono multirresolución (16–256 px)
│  └─ icon.png                Vista previa para el README
├─ .env.example               Plantilla de configuración (sí se versiona)
├─ .gitignore                 Ignora .env, bin/, obj/ y publish/
└─ .github/workflows/build.yml  Compilación automática en GitHub Actions
```

## Registro y solución de problemas

- Log: `%LOCALAPPDATA%\ElToqueDolar\tray.log` (se rota a `tray.log.old` al pasar de 256 KB).
- **No aparece el icono**: puede estar en el desplegable `^`; arrástralo a la barra. Comprueba también que el proceso `ElToqueDolar` siga abierto.
- **`Clave: FALTANTE` en el log**: falta `ELTOQUE_API_KEY` en el `.env` o en las variables de entorno.
- **`Iniciar con Windows`**: escribe el valor `ElToqueDolar` en `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` apuntando al ejecutable actual. Si mueves la carpeta, desactívalo y actívalo de nuevo desde el menú.

## Seguridad

- `.env` está en `.gitignore`: **no lo subas al repositorio**. Usa `.env.example` como plantilla.
- La carpeta `publish/` también está ignorada porque puede contener una copia del `.env`; no compartas una publicación con tu clave dentro.
