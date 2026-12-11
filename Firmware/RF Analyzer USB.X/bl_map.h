/*
 * File:   bl_map.h
 * Author: IDEAA Lab
 *
 * Mapa de memoria y protocolo del bootloader HID del MuRF (PIC16F1455).
 * Lo comparten el bootloader, la app de prueba y (en la fase 2) la app del MuRF.
 * La pagina web (web/index.html) usa los mismos valores: si cambias algo aqui,
 * cambialo tambien alli.
 *
 * Direcciones en PALABRAS de programa (en el .hex van x2).
 *
 *   0x0000-0x04FF  Bootloader (40 filas). 0x0004 salta a 0x0504.
 *   0x0500-0x1F7B  Aplicacion. Reset en 0x0500, interrupcion en 0x0504.
 *   0x1F7C         Version de la app (la pone la app con #ROM, opcional)
 *   0x1F7D         CRC-16 byte bajo  (lo escribe la web)
 *   0x1F7E         CRC-16 byte alto  (lo escribe la web)
 *   0x1F7F         Firma (lo escribe la web)
 *   0x1F80-0x1FFF  HEF: el bootloader nunca la borra ni la escribe
 */

#ifndef BL_MAP_H
#define BL_MAP_H

// --- Mapa de memoria ---
#define BL_END              0x04FF  // ultima palabra del bootloader
#define APP_START           0x0500  // vector de reset de la app
#define APP_ISR             0x0504  // vector de interrupcion de la app
#define APP_VER_ADDR        0x1F7C  // version de la app
#define APP_CRCL_ADDR       0x1F7D  // CRC (byte bajo)
#define APP_CRCH_ADDR       0x1F7E  // CRC (byte alto)
#define APP_SIG_ADDR        0x1F7F  // firma
#define APP_LIMIT           0x1F80  // primera palabra que NO es de la app (inicio HEF)
#define APP_SIG_ROW         0x1F60  // fila que contiene version, CRC y firma
#define APP_SIGNATURE       0x15A5  // valor de la firma
#define FLASH_ROW_WORDS     32

// --- Peticion de entrada al bootloader desde la app ---
// La app escribe BL_REQ_MAGIC en BL_REQ_ADDR (16 bits) y ejecuta reset_cpu().
// El bootloader solo lo acepta si el reset fue por instruccion RESET (PCON.nRI = 0).
// La app debe reservar esa posicion con #locate.
#define BL_REQ_ADDR         0x64E
#define BL_REQ_MAGIC        0x5AA5

// --- USB ---
// Mismo VID:PID que la app; se distinguen por bcdDevice, nombre y usage page 0xFF00.
#define BL_USB_VID          0x04D8
#define BL_USB_PID          0xE51A
#define BL_USB_BCD          0x0001  // bcdDevice del bootloader (la app usa 0x0100)

// --- Protocolo (informes HID de 64 bytes, sin report ID) ---
// Peticion:  [cmd, arg, addr_lo, addr_hi, datos...]
// Respuesta: [cmd, estado, ...]
#define BL_PROTO_VERSION    1
#define CMD_INFO            0x01    // -> [01, st, proto, bl_ver, valida, crc(2), app_ver(2), devid(2)]
                                    //    crc = CRC calculado de APP_START..APP_VER_ADDR
#define CMD_ERASE           0x02    // addr: borra una fila
#define CMD_DATA            0x03    // arg = mitad (0/1), bytes 4..35 = 16 palabras (LE) al buffer de fila
#define CMD_WRITE           0x04    // addr: borra la fila y escribe el buffer
#define CMD_RUN             0x06    // responde y reinicia (arranca la app si es valida)
// La integridad se comprueba al final con CMD_INFO (CRC de toda la app), no fila a fila.

#define ST_OK               0x00
#define ST_BAD_ADDR         0x01
#define ST_BAD_CMD          0x02

#endif /* BL_MAP_H */
