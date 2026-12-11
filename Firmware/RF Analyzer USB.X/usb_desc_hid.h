/*
 * File:   usb_desc_hid.h
 * Author: IDEAA Lab
 *
 * Descriptores USB de la variante HID del RF Analyzer USB (USB_HID=1).
 * Basado en usb_desc_custom_hid.h del MuRF.
 *
 * Un unico informe vendor (usage page 0xFF00, usage 3), sin report ID, de 64 bytes
 * en cada sentido, por EP1 interrupt cada 1 ms. El contenido es el mismo flujo de
 * bytes que por el puerto serie:
 *   byte 0      numero de bytes utiles (0..63)
 *   bytes 1..n  bytes del protocolo serie (ordenes de 7 bytes hacia el analizador,
 *               tramas de 13 bytes hacia el PC, hasta 4 por informe)
 * (el bootloader usa la usage 1 y el MuRF la 2, con la misma usage page)
 */

#ifndef __USB_DESCRIPTORS__
#define __USB_DESCRIPTORS__		//usb.c comprueba que existan

#define USB_HID_DEVICE			TRUE
#define USB_EP1_TX_ENABLE		USB_ENABLE_INTERRUPT
#define USB_EP1_TX_SIZE			64
#define USB_EP1_RX_ENABLE		USB_ENABLE_INTERRUPT
#define USB_EP1_RX_SIZE			64

#define HID_REPORT_SIZE			64
#define HID_PAYLOAD_MAX			(HID_REPORT_SIZE - 1)

#include <usb.h>

const char USB_CLASS_SPECIFIC_DESC[] = {
	0x06, 0x00, 0xFF,		// Usage Page (Vendor 0xFF00)
	0x09, 0x03,				// Usage (3)
	0xA1, 0x01,				// Collection (Application)
	0x15, 0x00,				//   Logical Minimum (0)
	0x26, 0xFF, 0x00,		//   Logical Maximum (255)
	0x75, 0x08,				//   Report Size (8 bits)
	0x95, HID_REPORT_SIZE,	//   Report Count (64)
	0x09, 0x03,				//   Usage (3)
	0x81, 0x02,				//   Input (Data, Variable, Absolute): tramas al PC
	0x09, 0x03,				//   Usage (3)
	0x91, 0x02,				//   Output (Data, Variable, Absolute): ordenes del PC
	0xC0					// End Collection
};

#define USB_CLASS_SPECIFIC_DESC_LEN	sizeof(USB_CLASS_SPECIFIC_DESC)

const int16 USB_CLASS_SPECIFIC_DESC_LOOKUP[USB_NUM_CONFIGURATIONS][1] = {
	0
};

const int16 USB_CLASS_SPECIFIC_DESC_LOOKUP_SIZE[USB_NUM_CONFIGURATIONS][1] = {
	USB_CLASS_SPECIFIC_DESC_LEN
};

#define USB_TOTAL_CONFIG_LEN	41

const char USB_CONFIG_DESC[] = {
	// Configuration Descriptor
	USB_DESC_CONFIG_LEN,
	USB_DESC_CONFIG_TYPE,
	USB_TOTAL_CONFIG_LEN, 0,
	1,							// interfaces
	0x01,						// numero de configuracion
	0x00,						// indice de string
	0x80,						// atributos (alimentado por el bus)
	USB_CONFIG_BUS_POWER / 2,

	// Interface Descriptor
	USB_DESC_INTERFACE_LEN,
	USB_DESC_INTERFACE_TYPE,
	0x00,						// numero de interface
	0x00,						// configuracion alternativa
	2,							// endpoints: EP1 IN y EP1 OUT
	0x03,						// clase HID
	0x00,						// subclase
	0x00,						// protocolo
	0x00,						// indice de string

	// HID Class Descriptor
	USB_DESC_CLASS_LEN,
	USB_DESC_CLASS_TYPE,
	0x11, 0x01,					// HID 1.11
	0x00,						// pais
	0x01,						// descriptores
	0x22,						// tipo: report
	USB_CLASS_SPECIFIC_DESC_LOOKUP_SIZE[0][0], 0x00,

	// Endpoint EP1 IN
	USB_DESC_ENDPOINT_LEN,
	USB_DESC_ENDPOINT_TYPE,
	0x81,
	USB_ENDPOINT_TYPE_INTERRUPT,
	USB_EP1_TX_SIZE, 0x00,
	0x01,						// 1 ms

	// Endpoint EP1 OUT
	USB_DESC_ENDPOINT_LEN,
	USB_DESC_ENDPOINT_TYPE,
	0x01,
	USB_ENDPOINT_TYPE_INTERRUPT,
	USB_EP1_RX_SIZE, 0x00,
	0x01						// 1 ms
};

#define USB_NUM_HID_INTERFACES	1
#define USB_MAX_NUM_INTERFACES	1

const char USB_NUM_INTERFACES[USB_NUM_CONFIGURATIONS] = {1};

const int16 USB_CLASS_DESCRIPTORS[USB_NUM_CONFIGURATIONS][1][1] = {
	18
};

#if (sizeof(USB_CONFIG_DESC) != USB_TOTAL_CONFIG_LEN)
	#error USB_TOTAL_CONFIG_LEN not defined correctly
#endif

const char USB_DEVICE_DESC[] = {
	USB_DESC_DEVICE_LEN,
	0x01,
	0x10, 0x01,					// USB 1.1
	0x00, 0x00, 0x00,			// clase, subclase y protocolo en la interface
	USB_MAX_EP0_PACKET_LENGTH,
	USB_CONFIG_VID & 0xFF, ((USB_CONFIG_VID >> 8) & 0xFF),
	USB_CONFIG_PID & 0xFF, ((USB_CONFIG_PID >> 8) & 0xFF),
	USB_CONFIG_VERSION & 0xFF, ((USB_CONFIG_VERSION >> 8) & 0xFF),
	0x01,						// fabricante
	0x02,						// producto
	0x03,						// numero de serie (Chrome recuerda el permiso de WebHID)
	USB_NUM_CONFIGURATIONS
};

#if (sizeof(USB_DEVICE_DESC) != USB_DESC_DEVICE_LEN)
	#error USB_DESC_DEVICE_LEN not defined correctly
#endif

const char USB_STRING_DESC_OFFSET[] = {0, 4, 24, 48};
#define USB_STRING_DESC_COUNT sizeof(USB_STRING_DESC_OFFSET)

const char USB_STRING_DESC[] = {
	//0: idioma (ingles EE. UU.)
	4, USB_DESC_STRING_TYPE, 0x09, 0x04,
	//1: fabricante
	20, USB_DESC_STRING_TYPE, 'I',0, 'D',0, 'E',0, 'A',0, 'A',0, ' ',0, 'L',0, 'a',0, 'b',0,
	//2: producto
	24, USB_DESC_STRING_TYPE, 'R',0, 'F',0, ' ',0, 'A',0, 'n',0, 'a',0, 'l',0, 'y',0, 'z',0, 'e',0, 'r',0,
	//3: numero de serie, el mismo en todas las placas (el PIC no tiene identificador unico)
	8, USB_DESC_STRING_TYPE, 'R',0, 'F',0, 'A',0
};

#endif /* __USB_DESCRIPTORS__ */
