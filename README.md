# WindowsPlay

App de escritorio para Windows (`.NET 10 WPF` + `WebView2`) y versión web en GitHub Pages que muestra paisajes reales en vivo (vídeo en directo) de lugares aleatorios del mundo, con un botón para cambiar al instante si no te convence el paisaje.

## Versión web (GitHub Pages)

[https://hersadev.github.io/WindowsPlay/](https://hersadev.github.io/WindowsPlay/)

En modo web se publica automáticamente el contenido de `wwwroot/` mediante GitHub Actions, usando el catálogo compartido `wwwroot/catalog.json` y guardando favoritos y cámaras personalizadas en `localStorage`.

## Funcionalidades

- **21 paisajes en vivo curados** repartidos en **Naturaleza**, **Playas**, **Montañas** y **Ciudades** (con cámaras de respaldo y autorreparación si un directo cae).
- **Cambio aleatorio instantáneo** (`Cambiar paisaje`, `Espacio` o `→`) e historial para volver atrás (`←`).
- **Descubrimiento de más cámaras en vivo** desde el panel lateral (`L`).
- **Favoritos persistentes** guardados localmente en `%LOCALAPPDATA%\WindowsPlay\favorites.json`.
- **Controles minimalistas auto-ocultables**: sonido (`M`), pausa/reanudar (`P`), encuadre Llenar/Completo (`Z`), pantalla completa (`F11` o doble clic) y apertura directa en YouTube.
- **Hora local en tiempo real** del lugar mostrado.

## Requisitos

- Windows 10/11
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Microsoft Edge WebView2 Runtime (incluido en Windows 11 y la mayoría de equipos con Windows 10)

## Cómo ejecutar

```powershell
dotnet run
```

O compilar y ejecutar el binario:

```powershell
dotnet build
.\bin\Debug\net10.0-windows\WindowsPlay.exe
```

## Atajos de teclado

| Tecla | Acción |
| --- | --- |
| `Espacio` / `→` | Cambiar paisaje |
| `←` | Paisaje anterior |
| `M` | Activar / silenciar sonido |
| `P` / `K` | Pausar / reanudar |
| `F` | Guardar / quitar de favoritos |
| `Z` | Cambiar encuadre (Llenar / Completo) |
| `L` | Abrir / cerrar lista y descubrimiento |
| `F11` / Doble clic | Pantalla completa |
