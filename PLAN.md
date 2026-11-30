# Plan de Implementación: GreenCap (Bandeja del Sistema + Scrolling Capture)

Plan técnico y hoja de ruta para construir **GreenCap**, una aplicación ligera en segundo plano que vive en la **bandeja del sistema de Windows** (*System Tray* / iconos ocultos junto al reloj), inicia automáticamente con Windows, permite capturar un área seleccionada al instante con **`Ctrl + Impr Pant`** y cuenta con **captura con desplazamiento automático (*scrolling capture*)** para capturar páginas web, documentos o listas completas en una sola imagen continua.

---

## 1. Requisitos Clave de Experiencia de Usuario

- **Aplicación residente en la Bandeja del Sistema (*System Tray*):**
  - Vive únicamente como icono en el área de notificaciones / iconos ocultos junto al reloj (sin ocupar espacio en la barra de tareas ni ventanas flotantes molestas).
  - Menú rápido al hacer clic derecho (o izquierdo) en el icono:
    - **Capturar área seleccionada** (`Ctrl + Impr Pant`)
    - **Captura con Scroll** (`Ctrl + Shift + Impr Pant`)
    - **Capturar ventana** / **Pantalla completa**
    - **Configuración** (carpeta de guardado, formato, atajos, inicio con Windows)
    - **Salir**
- **Inicio automático y silencioso con Windows:**
  - Se registra en `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (no requiere privilegios de administrador) para arrancar minimizada directamente en la bandeja del sistema al iniciar sesión.
  - Incluye opción en ajustes para activar/desactivar el inicio automático en cualquier momento.
- **Atajos globales de teclado (`RegisterHotKey`):**
  - **`Ctrl + Impr Pant`** (`MOD_CONTROL`, `VK_SNAPSHOT`): abre inmediatamente el overlay de selección de área.
  - **`Ctrl + Shift + Impr Pant`** (sugerido): inicia directamente el modo de **captura con scroll** sobre el área seleccionada.
  - *(Nota: usar `Ctrl + Impr Pant` evita conflictos con el Recortes/Snipping Tool de Windows 11 que suele interceptar `Impr Pant` sin modificadores).*

---

## 2. Stack Tecnológico Propuesto

> [!IMPORTANT]
> Antes de iniciar el desarrollo, confirma qué stack prefieres. La opción recomendada ofrece el mejor equilibrio entre rendimiento nativo en Windows, acceso directo a las APIs de pantalla/scroll y bajo consumo de memoria.

| Opción | Tecnología | Ventajas | Consideraciones |
| :--- | :--- | :--- | :--- |
| **A (Recomendada)** | **C# / .NET 8 (WPF)** | Acceso nativo a Win32 (`GDI+`, `DWM`, `SendInput`, `RegisterHotKey`), excelente manejo de Multi-DPI, UI fluida para overlay y editor, binario ligero. | Solo Windows. |
| **B (Multiplataforma)** | **Tauri (Rust + React/TS)** | Interfaz moderna, muy bajo consumo de RAM, ejecutable pequeño, arquitectura limpia entre captura (Rust) y UI (Web). | Requiere toolchain de Rust y bindings Win32 en Rust. |
| **C (Prototipado rápido)** | **Python (PySide6 + mss + OpenCV)** | Desarrollo muy rápido; OpenCV/NumPy simplifican el algoritmo de *stitching* (cosido de imágenes). | Ejecutable empaquetado más pesado (~80–150 MB). |

*(El resto del plan asume la **Opción A: C# / .NET 8 WPF**, aunque la arquitectura del motor de captura con scroll aplica a cualquiera de las tres opciones).*

---

## 3. Arquitectura del Sistema

```mermaid
flowchart TD
    Startup["Inicio de Windows (Registro HKCU\\...\\Run)"] --> Tray["Icono en Bandeja del Sistema (System Tray)"]
    Hotkey["Atajo Global (Ctrl + Impr Pant / Ctrl + Shift + Impr Pant)"] --> Overlay["Overlay de Selección (Área / Ventana / Scroll)"]
    Tray --> Overlay
    Overlay --> Modes{"Modo de Captura"}
    Modes --> Static["Captura Estática (Área, Pantalla, Ventana)"]
    Modes --> Scroll["Motor de Captura con Scroll"]
    
    subgraph ScrollEngine["Motor de Captura con Scroll"]
        S1["1. Capturar Frame F(n)"] --> S2["2. Simular Scroll (SendInput)"]
        S2 --> S3["3. Esperar renderizado (150-300ms)"]
        S3 --> S4{"¿Cambió la imagen o se presionó Esc?"}
        S4 -- "Sí cambió" --> S1
        S4 -- "Sin cambios / Fin" --> S5["4. Detectar Sticky Headers / Footers"]
        S5 --> S6["5. Calcular Solapamiento (Stitching)"]
        S6 --> S7["6. Ensamblar Imagen Final"]
    end

    Scroll --> S1
    Static --> Output["Vista Previa / Editor / Portapapeles / Guardar"]
    S7 --> Output
```

---

## 4. Diseño Detallado de la Captura con Scroll (Scrolling Capture)

Esta es la parte técnicamente más compleja y valiosa de la aplicación. Se dividirá en dos módulos bien definidos:

### 4.1. Selección y Control de Desplazamiento
1. **Selección del área:** El usuario selecciona una región rectangular (o hace clic en el área de contenido de una ventana) que contiene la barra de desplazamiento.
2. **Desplazamiento automático:**
   - Se posiciona el cursor dentro del área seleccionada y se envían eventos de rueda de ratón mediante Win32 `SendInput` (`MOUSEEVENTF_WHEEL`) con pasos controlados (evitando desplazamientos mayores al 70% de la altura visible para garantizar solapamiento suficiente entre capturas).
   - **Pausa adaptativa:** Espera configurable (por defecto ~200 ms) para permitir que aplicaciones con *smooth scrolling* (navegadores, VS Code, PDF) terminen de animar y renderizar contenido *lazy-loaded*.
3. **Condiciones de parada segura:**
   - **Detección de final:** Si el frame actual es visualmente idéntico al anterior (diferencia de píxeles bajo un umbral mínimo tras 2 intentos consecutivos), se asume que se llegó al final del scroll.
   - **Cancelación manual:** Presionar `Esc` o hacer clic detiene la captura inmediatamente y ensambla lo capturado hasta ese momento.
   - **Límite de seguridad:** Tope configurable (ej. máximo 50 frames o 30,000 px de altura) para evitar bucles infinitos en sitios con *scroll infinito* (redes sociales).

### 4.2. Algoritmo de Cosido (*Image Stitching*)
1. **Detección de elementos fijos (*Sticky Headers / Footers*):**
   - Al comparar el Frame 0 y el Frame 1, se identifican franjas en los bordes superior e inferior que permanecieron exactamente iguales (ej. barras de navegación fijas o barras de estado).
   - Esas franjas fijas se conservan únicamente en el primer frame (header) y en el último frame (footer), recortándolas de los frames intermedios para evitar repeticiones.
   - Se excluye también el margen derecho de la barra de desplazamiento (*scrollbar*) al calcular coincidencias, ya que el pulgar del scroll cambia de posición en cada frame.
2. **Búsqueda de solapamiento (*Overlap Matching*):**
   - Se toma una banda horizontal representativa cerca del borde inferior útil de $F_{n-1}$ (en escala de grises para velocidad).
   - Se busca su mejor coincidencia vertical dentro de $F_n$ minimizando la **Suma de Diferencias Absolutas (SAD)** o maximizando la correlación normalizada.
   - El desplazamiento exacto $\Delta y$ determina qué porción nueva de $F_n$ se añade al lienzo final.
3. **Fallback / Ajuste:** Si un frame contiene elementos animados (un video o banner) y la confianza del emparejamiento es baja, se registra una advertencia y se permite un ajuste manual o se aplica un recorte conservador.

---

## 5. Editor de Imágenes estilo Greenshot (Enfocado en Tutoriales)

Al finalizar cualquier captura (estándar o con scroll), GreenCap ofrecerá un **menú rápido post-captura** (estilo Greenshot: *Abrir en el editor*, *Copiar al portapapeles*, *Guardar*, *Guardar como...*) o podrá configurarse para abrir directamente el **Editor de GreenCap**.

### 5.1. Arquitectura del Lienzo (Capas Vectoriales Editables)
- Todas las anotaciones viven como **objetos vectoriales independientes** sobre la imagen base: se pueden seleccionar, mover, redimensionar, reordenar, cambiar color/grosor o eliminar antes de exportar.
- **Historial completo de Deshacer / Rehacer** (`Ctrl + Z` / `Ctrl + Y`).
- **Navegación cómoda para capturas largas (scroll):** Zoom fluido (`Ctrl + Rueda`), ajuste automático al ancho de ventana y desplazamiento suave.

### 5.2. Herramientas Versátiles para Crear Tutoriales
| Categoría | Herramientas | Uso en Tutoriales |
| :--- | :--- | :--- |
| **Guía paso a paso** | **Pasos numerados automáticos** (`1`, `2`, `3`...) | Marcar secuencias de clics con círculos numerados autoincrementales (reiniciables). |
| **Señalización** | **Flechas**, líneas, rectángulos, elipses | Señalar botones, campos y secciones con color, grosor y sombra personalizables. |
| **Explicaciones** | **Cuadros de texto** y **Globos / Callouts** | Añadir notas explicativas con fondo contrastado, borde y flecha apuntadora. |
| **Énfasis visual** | **Resaltador fluorescente** y **Efecto Foco (*Spotlight*)** | Destacar texto o atenuar el resto de la imagen dejando brillante solo la zona clave. |
| **Privacidad** | **Desenfoque (*Blur*)** y **Pixelado** | Ocultar contraseñas, correos, tokens, nombres o datos sensibles antes de compartir. |
| **Acabado** | **Recorte (*Crop*)**, **Borde** y **Sombra paralela** | Dejar las imágenes limpias y con presentación profesional listas para documentación. |

### 5.3. Exportación Rápida desde el Editor
- **`Ctrl + C`:** Aplana la imagen + anotaciones y la copia al portapapeles (lista para pegar en Word, Notion, Confluence, Teams, PowerPoint, etc.).
- **`Ctrl + S` / `Ctrl + Shift + S`:** Guardado rápido con plantilla de nombre (`GreenCap_yyyy-MM-dd_HH-mm-ss.png`) o diálogo *Guardar como* (PNG, JPG, WebP).

---

## 6. Estructura de Fases (Roadmap)

### Fase 1: Bandeja del Sistema, Autostart, `Ctrl + Impr Pant` y Capturas Estándar
- Inicializar el proyecto en `d:\codigo\greenCap`.
- Configurar manifiesto de aplicación con **Per-Monitor DPI Awareness v2** (crucial para pantallas 4K/escalado 125%–200% y configuraciones multi-monitor).
- Implementar la aplicación residente en la **Bandeja del Sistema (*System Tray*)** sin ventana principal abierta ni icono en la barra de tareas, con menú contextual completo al hacer clic.
- Implementar el servicio de **Inicio con Windows** (lectura/escritura en `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`).
- Registrar el atajo global **`Ctrl + Impr Pant`** (`RegisterHotKey` con `MOD_CONTROL | MOD_NOREPEAT` y `VK_SNAPSHOT`) para lanzar la captura de área seleccionada, más `Ctrl + Shift + Impr Pant` para captura con scroll.
- Implementar overlay de selección a pantalla completa (rectángulo con dimensiones en vivo, lupa de píxeles y detección de ventanas mediante `DwmGetWindowAttribute`).
- Menú rápido post-captura (estilo Greenshot) y acciones directas de portapapeles/guardado.

### Fase 2: Motor de Captura con Scroll (Scrolling Capture)
- Implementar el controlador de scroll automático (`SendInput`) con indicador visual flotante no intrusivo ("Capturando... Presiona Esc para detener").
- Implementar el motor de *stitching* (conversión rápida a buffer de píxeles, exclusión de scrollbar, detección de *sticky headers*, cálculo de solapamiento SAD y ensamblado del bitmap final).
- Agregar configuraciones ajustables para scroll: retardo entre pasos, distancia de scroll y altura máxima.

### Fase 3: Editor de Anotaciones estilo Greenshot (para Tutoriales)
- Lienzo vectorial con zoom/scroll para capturas normales y largas, selección de objetos, propiedades (color, grosor, fuente, opacidad) y `Ctrl+Z` / `Ctrl+Y`.
- Herramientas completas para tutoriales: **pasos numerados (1, 2, 3...)**, **flechas**, **globos/callouts**, **texto**, **rectángulos/elipses**, **resaltador**, **efecto foco (spotlight)**, **desenfoque/pixelado** y **recorte + sombra/borde**.
- Exportación aplanada directa a portapapeles (`Ctrl+C`) y archivo (`Ctrl+S`).
- Panel de configuración completo (inicio con Windows, destino post-captura por defecto, carpeta/formato de guardado, atajos personalizados).

### Fase 4: Pruebas y Empaquetado
- Pruebas de precisión y rendimiento en distintos escenarios reales.
- Generación de ejecutable autocontenido (*single-file* portable o instalador).

---

## 7. Plan de Verificación

### Pruebas Automatizadas (Unitarias)
- **Motor de Stitching:** Generar imágenes sintéticas largas divididas en frames con solapamientos conocidos (30%, 50%, 70%), con y sin *sticky headers* simulados, y verificar que la imagen reconstruida coincida píxel a píxel con la original.
- **Detección de fin de scroll:** Verificar que dos frames idénticos disparen la parada automática.
- **Editor (Undo/Redo y Renderizado):** Verificar pila de deshacer/rehacer y exportación aplanada con dimensiones exactas.

### Pruebas Manuales en Aplicaciones Reales
1. **Bandeja del Sistema y Autostart:** Verificar que la app arranque silenciosamente únicamente en el área de iconos ocultos (sin ventana en la barra de tareas), muestre su menú contextual y cree/elimine correctamente la clave en `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.
2. **Atajo `Ctrl + Impr Pant`:** Probar que funcione desde cualquier aplicación activa (navegador, escritorio, editor) sin entrar en conflicto con la herramienta Recortes de Windows.
3. **Captura con Scroll:** Probar en navegador con *sticky header*, editor de código/documento largo y cancelación con `Esc`.
4. **Editor estilo Greenshot:** Abrir una captura normal y una captura larga con scroll en el editor, añadir pasos numerados (1, 2, 3), flechas, globos de texto, desenfoque y efecto foco, copiar con `Ctrl+C` y pegar en un documento verificando nitidez.
5. **Multi-monitor y DPI mixto:** Probar capturas entre un monitor al 100% y otro al 150% de escala.

---

## Decisión Pendiente
- **Stack tecnológico:** ¿Confirmamos **C# / .NET 8 (WPF)** para iniciar la implementación en `d:\codigo\greenCap`? *(Ideal para integración nativa con la bandeja del sistema, Win32, captura con scroll y un editor vectorial fluido en WPF).*
