/*
 * File:   ws2812_min.c
 * Author: IDEAA Lab
 *
 * Envio minimo a la tira WS2812 del MuRF (RC5, 5 LEDs, orden GRB) a 48 MHz.
 * Lo usan el bootloader y la app de prueba. Sin interrupciones durante el envio
 * (el bootloader no las usa; la app de prueba las desactiva).
 *
 * Temporizacion igual que la que genera led_pixels_library a 48 MHz (Tcy = 83,3 ns):
 *   bit 0: 4 Tcy alto (333 ns), bit 1: 10 Tcy alto (833 ns), periodo 15 Tcy (1,25 us)
 * (los WS2812B recientes leen como 1 un bit 0 de mas de ~380 ns: todo blanco)
 */

#ifndef WS2812_MIN_C
#define WS2812_MIN_C

#if getenv("CLOCK") != 48000000
#error "ws2812_min.c necesita 48 MHz"
#endif
#if getenv("SFR:LATC") != 0x10E
#error "ws2812_min.c asume LATC en 0x10E (banco 2)"
#endif

#define WS_NUM_LEDS		5

// Variables en el banco 2 (mismo banco que LATC) para no cambiar de banco en el bucle
int8 ws_val;
int8 ws_cnt;
#locate ws_val = 0x16E
#locate ws_cnt = 0x16F

void ws_byte(int8 v){
	ws_val = v;
	ws_cnt = 8;
#asm ASIS
	MOVLB	2
ws_loop:
	BSF		0x0E, 5		// c0   LATC.5 = 1
	LSLF	0x6E, F		// c1   C = bit mas significativo
	NOP					// c2
	BTFSS	0x03, 0		// c3   si C = 1 salta
	BCF		0x0E, 5		// c4   bit 0: baja tras 4 Tcy
	NOP					// c5
	NOP					// c6
	NOP					// c7
	NOP					// c8
	NOP					// c9
	BCF		0x0E, 5		// c10  bit 1: baja tras 10 Tcy
	NOP					// c11
	DECFSZ	0x6F, F		// c12
	GOTO	ws_loop		// c13-c14
	MOVLB	0			// CCS da por hecho que toda funcion vuelve con BSR = 0:
						// sin esto, lo que sigue a ws_led0() escribe en el banco 2
#endasm
}

// Pone el LED 0 (LED de estado) en el color dado y apaga los otros 4
void ws_led0(int8 r, int8 g, int8 b){
	int8 i;
	ws_byte(g);
	ws_byte(r);
	ws_byte(b);
	for(i = (WS_NUM_LEDS - 1) * 3; i != 0; i--){
		ws_byte(0);
	}
}

#endif
