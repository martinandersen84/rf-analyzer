/*
 * File:   project.h
 * Author: IDEAA Lab
 *
 * RF Analyzer con USB nativo (HID; CDC como alternativa) para PIC16F1455.
 * EN PRUEBAS sobre la placa del MuRF: receptor RF en RC1 (INT), LED WS2812
 * en RC5, pulsador SYNC en RA3. Emisor RF en RC2 (libre en el MuRF).
 *
 * Habla el mismo protocolo serie que el analizador con CH340 (firmware 1.4).
 * Dos variantes, segun RFA_HID (build.ps1 / build.ps1 -Cdc):
 *  - HID (RFA_HID=1, la elegida): sin puerto COM ni drivers; los mismos bytes
 *    van en informes HID de 64 bytes (ver usb_desc_hid.h). La usan la web
 *    (WebHID) y la CLI (--port hid).
 *  - CDC (RFA_HID=0, alternativa): puerto COM virtual; la aplicacion de
 *    Windows, la CLI y la web funcionan igual que con el CH340.
 * Corre sobre el bootloader HID del MuRF (bl_map.h): app reubicada en APP_START.
 *
 * bl_map.h, ws2812_min.c y fuses.h son copias de MuRF/Frimware/MuRF.X
 * (commit 31b6b19). Si el MuRF cambia el mapa del bootloader, hay que copiar
 * de nuevo bl_map.h y recompilar.
 */

#ifndef PROJECT_H
#define PROJECT_H

#include <16F1455.h>

#ifndef RELEASE
#define RELEASE		FALSE		//sin PROTECT mientras este en pruebas
#endif
#include "fuses.h"

//--- Reubicacion para el bootloader HID ---------------------------------------
#include "bl_map.h"
#build(reset=APP_START, interrupt=APP_ISR)
#org 0x0000, BL_END {}						//zona del bootloader
#org APP_CRCL_ADDR, APP_SIG_ADDR {}			//CRC y firma: los escribe el grabador

#use delay(internal=48MHz, clock=48MHz, USB_FULL, act=USB)

//--- Version -------------------------------------------------------------------
//BCD: 0x0010 = 0.1.0. La leen el bootloader (INFO) y el descriptor USB.
#define FW_VERSION_BCD		0x0010
#rom APP_VER_ADDR = {FW_VERSION_BCD}

//--- Pines ---------------------------------------------------------------------
#use fast_io(A)
#use fast_io(C)
#byte PORTA	= getenv("SFR:PORTA")
#byte PORTC	= getenv("SFR:PORTC")
#byte LATC	= getenv("SFR:LATC")

#bit BTN_SYNC	= PORTA.3		//pulsador SYNC (activo a nivel bajo)
#bit RF_IN		= PORTC.1		//receptor RF (INT)
#bit RF_TX		= LATC.2		//emisor RF (rf_tx.c necesita el #bit RF_TX)

#define TRIS_A		0b00111111	//todo entradas (RA0/RA1 son D+/D-)
#define WPU_A		0b00001000	//pull-up en RA3 (SYNC)
#define TRIS_C		0b11011011	//RC2 (RF TX) y RC5 (WS2812) salidas

//--- USB -----------------------------------------------------------------------
#ifndef RFA_HID
#define RFA_HID		1			//HID por defecto; 0 = CDC
#endif

//PROVISIONAL: PID de las demos CDC (000A) y HID personalizado (003F) de Microchip.
//Antes de fabricar hace falta un PID propio (sublicencia de Microchip), distinto
//del MuRF (04D8:E51A).
#define USB_CONFIG_VID			0x04D8
#if RFA_HID
#define USB_CONFIG_PID			0x003F
#else
#define USB_CONFIG_PID			0x000A
#endif
#define USB_CONFIG_VERSION		FW_VERSION_BCD
#define USB_CONFIG_BUS_POWER	100

#if RFA_HID
#include <pic16f_usb.h>
#include "usb_desc_hid.h"
#include <usb.c>
#else

#define USB_STRINGS_OVERWRITTEN
char const USB_STRING_DESC[] = {
	//0: idioma (ingles EE. UU.)
	4, 3, 0x09, 0x04,
	//1: fabricante
	20, 3, 'I',0, 'D',0, 'E',0, 'A',0, 'A',0, ' ',0, 'L',0, 'a',0, 'b',0,
	//2: producto
	24, 3, 'R',0, 'F',0, ' ',0, 'A',0, 'n',0, 'a',0, 'l',0, 'y',0, 'z',0, 'e',0, 'r',0
};

#include <usb_cdc.h>
#endif

//--- Protocolo serie (igual que Firmware/RF Analyzer.X/project.h) ----------------
#define HEADER1			0xFF
#define HEADER2			0x55

#define DEVICE_ID_HI		0x52		//"RFA"
#define DEVICE_ID_MI		0x46
#define DEVICE_ID_LO		0x41
#define SERIAL_PROTOCOL_VERSION	1
#define CAP_RF_RX_TX		0x01
#define CAP_TX_ACK			0x02
#define CAP_FREE_TIMING		0x04
#define CAP_RX_SESSION		0x08
#define CAP_USB_UPDATE		0x10	//bit 4: acepta la orden de entrar en el bootloader
#define DEVICE_CAPABILITIES	(CAP_RF_RX_TX | CAP_TX_ACK | CAP_FREE_TIMING | CAP_RX_SESSION | CAP_USB_UPDATE)

//Orden de entrar en el bootloader: FF 55 52 46 41 FF 42. Un firmware con CH340
//la rechaza como emision (255 ms esta fuera de 10..100), asi que no emite nada.
#define BOOT_CMD_1			0xFF
#define BOOT_CMD_2			0x42	//'B'

#define TX_ACK_MARKER_1		0x54	//'T'
#define TX_ACK_MARKER_2		0x58	//'X'
#define TX_STATUS_OK		0x00
#define TX_STATUS_REJECTED	0x01

#define TX_FRAME_MS_MIN		10
#define TX_FRAME_MS_MAX		100

#define TX_BUFF_LEN		13
#define RX_BUFF_LEN		7

//--- Tiempos (Timer2: 4/3 us por tick, interrupcion cada 200 us) -------------------
#define TIMER2_OVERFLOW_US		200

#define LED_HOLD_MS				200
#define LED_HOLD_TICKS			((int16)(((int32)LED_HOLD_MS * 1000) / TIMER2_OVERFLOW_US))
#define LED_REPEAT_MAX_US		250000

#define SESSION_TIMEOUT_MS		5000
#define SESSION_TIMEOUT_TICKS	((int16)(((int32)SESSION_TIMEOUT_MS * 1000) / TIMER2_OVERFLOW_US))

#define CMD_IDLE_TIMEOUT_TICKS	100		//20 ms sin bytes: se descarta una orden a medias
#define SYNC_BOOT_TICKS			10000	//SYNC pulsado 2 s: entrar en el bootloader
#define SLOW_TASKS_TICKS		5		//USB, LED y SYNC cada 1 ms

//--- Variables ------------------------------------------------------------------
volatile int32 VueltasTimer2 = 0;
volatile int16 LedHoldTicks = 0;
volatile int1 flagLedRx = FALSE;
volatile int8 CmdIdleTicks = 0;		//satura en 255
volatile int16 SessionTicks = 0;
volatile int1 flagSession = FALSE;
volatile int16 SyncHeldTicks = 0;
volatile int8 SlowTasksTicks = 0;
volatile int1 flagSlowTasks = FALSE;
int1 RfListening = FALSE;
int1 HasPreviousRFFrame = FALSE;
int32 TiempoEntreRecepciones = 0;
int32 LastRFCode = 0;

char RxBuff[RX_BUFF_LEN];
int8 RxIndex = 0;

#if RFA_HID
char HidRx[HID_REPORT_SIZE];
char HidTx[HID_REPORT_SIZE];		//HidTx[0] = bytes utiles
int8 HidTxLen = 0;
#endif

//Peticion de entrada al bootloader (posicion fija compartida con el bootloader)
int16 bl_req;
#locate bl_req = BL_REQ_ADDR

#include "ws2812_min.c"

//--- Libreria RF (la misma que el analizador con CH340, sin cambios) ---------------
#include "../RF Analyzer.X/rf_library/rf_remotes.h"
#define RF_TRAMA_MINIMA		12
//V4: el WS580 pega los pulsos cortos de las tramas de menos de 26 ms.
#define RF_DECODE_V4
#include "../RF Analyzer.X/rf_library/rf_rx.c"
#define RF_TX_NO_LEGACY
#include "../RF Analyzer.X/rf_library/rf_tx.c"

rfRemote Recibido;
rfRemote Transmision;

#endif /* PROJECT_H */
