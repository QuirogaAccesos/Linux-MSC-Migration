# AA.Pango.App (Exit) — build completo con recibo Verizon/Evertec (PR)

Esta es la app **real del kiosco** (`AA.Pango.App.exe`, compilada desde el proyecto
`AA.Pango.App.Exit`), con `PaymentProcessor = "Verizon"` activado en el `.config` **y**
con el recibo `PrintInvoicePR` nuevo — el mismo formato ya validado y aprobado en la
certificación Pre-lite de Evertec (todos los campos que exigen: host, batch, terminal/
merchant ID, tipo y últimos 4 de la tarjeta, entry type, auth code, invoice, trace,
reference, desglose de impuestos, Control Number, datos EMV — la línea de firma va
solo en el Merchant Copy, que esta app no imprime).

## Qué cambió respecto al paquete anterior

Hasta ahora la app imprimía, con cualquier proveedor (AMP, GlobalCom o Verizon), el mismo
recibo simple de siempre (Receipt#/Auth Number/Amount/Date). Con este paquete, cuando
`PaymentProcessor = "Verizon"`, un cobro aprobado imprime en su lugar el recibo completo
que exige Evertec — el mismo que ya se probó de punta a punta en la certificación
(`CertConsole`), incluyendo el ajuste para impresora térmica de **58mm**.

`PrintInvoice` (el recibo original) **no se tocó** — AMP y GlobalCom siguen imprimiendo
exactamente igual que siempre.

### Nuevas claves en `AA.Pango.App.exe.config` (sección `<appSettings>`)

Todas con prefijo `ReceiptPR-` para no chocar con las que ya usan AMP/GlobalCom
(`ReceiptHeader1-6`/`ReceiptFooter1-6`, que siguen intactas):

| Clave | Valor en este paquete | Para qué |
|---|---|---|
| `ReceiptPR-StoreName` | `Mobile Smart City` | Encabezado del recibo |
| `ReceiptPR-StoreAddress` | *(vacío)* | Encabezado — poner la dirección real |
| `ReceiptPR-City` | *(vacío)* | Encabezado — poner la ciudad real |
| `ReceiptPR-DateFormat` / `ReceiptPR-TimeFormat` | `MMM dd, yy` / `HH:mm:ss` | Formato de fecha/hora impresas |
| `ReceiptPR-Footer1/2/3` | `*** CUSTOMER COPY ***` / `Thank you for being our` / `valued customer` | Pie del recibo, editable |
| `ReceiptPR-PaperWidthMm` | `58` | Ancho real del rollo térmico — cambiar a `80` si aplica |
| `ReceiptPR-LineWidthChars` | `32` | Caracteres por línea a ese ancho — subir si el papel es más ancho |
| `ReceiptPR-FontName` / `ReceiptPR-FontSize` | `Consolas` / `7` | Fuente del recibo |

El QR y el logo del negocio siguen siendo los mismos de siempre (`QrPrint`,
`TicketQrText`, `TicketQrLogo`, `QrBussinesLogo`, `LogoBussines`,
`QrLogoWidth`/`QrLogoHeight`) — no hay que duplicarlos, `PrintInvoicePR` reutiliza esas
mismas claves.

## Requisitos para correrla

- Windows con **.NET Framework 4.8** instalado.
- Conectividad de red hacia `PangoUrl` (la API en la nube de Pango).
- Conectividad de red hacia el **datáfono Verizon** (`PaymentProcessor-Verizon-Host`).
- Impresora configurada como predeterminada en Windows (para el recibo).
- Opcional/físico: lector de código de barras/QR, controlador de barrera "Picob" (puerto
  serial `PicovComPort`). Si no están conectados, la app no debería crashear, solo que sin
  control de barrera/lector.

## Cómo correrla

1. Copia toda esta carpeta a la máquina de prueba (misma red que el datáfono Verizon).
2. Revisa/edita `AA.Pango.App.exe.config` si necesitas otros valores (host del datáfono,
   dirección/ciudad del recibo, ancho de papel, etc.).
3. Doble clic en `AA.Pango.App.exe`.
4. Revisa la carpeta `logs\` (se crea junto al `.exe`) si algo no arranca bien.

## Correcciones aplicadas (2do rechazo de Evertec, 2026-09)

Evertec rechazó la certificación por segunda vez, esta vez por presentación del recibo,
no por las transacciones. Este paquete ya trae las correcciones que aplican al **Customer
Copy** (el único que imprime esta app real — nunca genera Merchant Copy, es una máquina
desatendida):

1. **Fix de impresora térmica**: el mensaje "CARD HOLDER ACKNOWLEDGES..." a veces no
   salía impreso — la causa era que el código podía elegir un tamaño de papel del driver
   que coincidía en ancho pero no tenía suficiente alto, cortando la cola del recibo.
   Ahora se exige también un alto mínimo antes de aceptar un tamaño del driver.
2. **Entry Type**: ahora se muestra `S` (no `MSR`) para Debit/swipe y `M` (no `MANUAL`)
   para ATH Móvil.
3. **ATH Móvil**: ya no se imprime el Customer Copy para este tipo de pago (Evertec así
   lo exige) — la venta se procesa igual, solo se omite la impresión del recibo.
4. **`last_reference`**: se agrega (en blanco) al `/sale` real que manda esta app al
   datáfono — Evertec lo exige en todos los Request.

## Corrección aplicada (4to rechazo de Evertec, 2026-09-17)

5. **Se QUITÓ el mensaje "CARD HOLDER ACKNOWLEDGES RECEIPT..." del Customer Copy**:
   ese texto legal es exclusivo del Merchant Copy según las plantillas HTML oficiales
   de Evertec (verificado directamente en su PDF "Información de recibos para los
   integradores", páginas 46-56 — en los 3 ejemplos, el bloque solo aparece antes del
   footer "MERCHANT COPY", nunca antes de "CUSTOMER COPY") y confirmado por Hans
   Corujo. El rechazo anterior pedía agregarlo también al Customer Copy, pero eso fue
   un error de esa comunicación — esta app (que solo imprime Customer Copy) ya no lo
   incluye.
6. **Fecha en mayúsculas**: el mes ahora sale "SEP" en vez de "Sep" en el Customer
   Copy, igual que en los ejemplos del PDF oficial de Evertec.

## Qué SÍ está validado, y qué falta

✅ **Validado:**
- Compila sin errores contra el resto de la solución.
- El camino de pago Verizon (`logon` + `sale` + parseo de respuesta) y el formato del
  recibo (todos los campos, ajuste a 58mm, Entry Type, omisión en ATH Móvil) ya se
  probaron de punta a punta en `CertConsole`, contra el datáfono y la impresora reales.

✅ **Validado también en ESTA app completa (`AA.Pango.App.exe`)**: el usuario ya hizo
cobros reales con ella desde el flujo del kiosco (whitelist → cobro →
`ProcessPaymentToApi` → impresión), no solo desde `CertConsole`.

Si algo falla, lo más rápido para diagnosticar es revisar `logs\` y decir qué error
aparece.

## Correcciones aplicadas (2da auditoría del PDF oficial, 2026-09-18)

Se releyó el PDF de Evertec completo desde cero y se comparó contra lo que realmente
imprime esta app. Tres ajustes que sí afectan el Customer Copy (el único que imprime
el kiosco):

7. **Etiqueta "PIN Verified Online"**: antes se imprimía una línea suelta con el valor
   crudo de `card_acceptor_id` (`ONLINE` o `NONE`). El PDF dice imprimir la **etiqueta**
   "PIN Verified Online" solo cuando el cliente digitó PIN. Ahora sale esa etiqueta
   únicamente si el campo viene `ONLINE`; en el resto de los casos no sale nada.
8. **PAN enmascarado**: antes salía `VISA 0011`; ahora `VISA *************0011`
   (13 asteriscos fijos + últimos 4, como en los 3 ejemplos del PDF). El datáfono solo
   devuelve los últimos 4 dígitos, el enmascarado lo agrega el código.
9. **Etiquetas con el texto exacto del PDF**: `TERM:`→`TERMINAL ID:`,
   `MERCH:`→`MERCHANT ID:`, `AUTH:`→`AUTH.CODE:`, `REF:`→`REFERENCE:`,
   `RED TAX:`→`REDUCED STATE TAX:`, `MUNI TAX:`→`MUNICIPAL TAX:`, `TIP/CASH:`→`TIP:`
   (todas caben en los 32 caracteres del rollo de 58mm).

## Control Number sin línea de firma (2026-09-18)

10. Según el PDF de Evertec, la línea de firma es exclusiva del Merchant Copy; el
    Customer Copy (el único que imprime esta app) lleva el **Control Number** en su
    lugar. Antes se imprimían las dos cosas — ya se quitó la línea de firma.

El **Entry Type se mantiene como `S`/`M`**, según lo que Evertec indicó la última vez.

## El recibo ahora lo arma el datáfono (2026-09-18)

11. La app pide `"receipt_output":"html"` en cada `/sale` (clave
    `PaymentProcessor-Verizon-ReceiptOutput`, antes en `"NO"`), y el datáfono devuelve
    el **Customer Copy ya compuesto**. Eso es lo que se imprime, convertido a texto
    plano para el rollo de 58mm.

    Ventaja: el orden de los campos, las etiquetas, el enmascarado del PAN, qué va en
    la copia del cliente y hasta el **nombre y dirección del comercio** salen del
    terminal — que es exactamente lo que Evertec certifica. Ya no los decidimos
    nosotros, así que desaparece la categoría de rechazos por formato de recibo.

    Esto también resuelve el hueco de `ReceiptPR-StoreAddress` / `ReceiptPR-City`
    vacíos: esos valores ya no se usan cuando el terminal devuelve el recibo.

    Si el datáfono no devuelve recibo (equipo viejo, o si pones la clave en `"NO"`), la
    app vuelve sola a componerlo como antes — ese camino quedó intacto como respaldo.
