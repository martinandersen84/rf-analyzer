/* 
 * File:   project.h
 * Author: Martin
 *
 * Created on 5 de marzo de 2019, 17:09
 */

#ifndef PROJECT_H
#define	PROJECT_H

#if defined(PIC_12F1840)
#include <12F1840.h>
#elif defined(PIC_16F1825)
#include <16F1825.h>

#bit TXCKSEL = getenv("bit:TXCKSEL");
#endif

#include "fuses.h"
#include "port.h"

#use delay(clock=32000000)

//#define RF_RX_TIMER0		//para que cuente con el timer0
//#define RF_MANTENIDO_TIME_OUT	1000	//cuanto tiempo tiene que pasar para que se interprete como que no esta mantenido (en mS)

//constantes
#define HEADER1			0xFF
#define HEADER2			0x55

//Legacy-compatible discovery request: FF 55 52 46 41 00 00 ("RFA").
#define DEVICE_ID_HI		0x52
#define DEVICE_ID_MI		0x46
#define DEVICE_ID_LO		0x41
#define SERIAL_PROTOCOL_VERSION	1
#define CAP_RF_RX_TX		0x01	//bit 0: RF receive and transmit
#define CAP_TX_ACK			0x02	//bit 1: replies to every TX command with a TX ack frame
#define CAP_FREE_TIMING		0x04	//bit 2: accepts any frame time in TX_FRAME_MS_MIN..TX_FRAME_MS_MAX
#define CAP_RX_SESSION		0x08	//bit 3: receives only while the host keeps sending commands
#define DEVICE_CAPABILITIES	(CAP_RF_RX_TX | CAP_TX_ACK | CAP_FREE_TIMING | CAP_RX_SESSION)

//TX ack (13 bytes): FF 55 52 46 41 54 58 frame_ms reps Hi Mi Lo status
//An RX report can never carry these bytes: they would mean a ~1400 s frame.
#define TX_ACK_MARKER_1		0x54	//'T'
#define TX_ACK_MARKER_2		0x58	//'X'
#define TX_STATUS_OK		0x00	//transmitted
#define TX_STATUS_REJECTED	0x01	//invalid frame time or zero repetitions; nothing transmitted

//Every frame time in this range is sent with rf_library's RF_TX_Send().
#define TX_FRAME_MS_MIN		10
#define TX_FRAME_MS_MAX		100

#define ENCENDIDO		TRUE
#define APAGADO			FALSE

#define TX_BUFF_LEN		13
#define RX_BUFF_LEN		7

//Timer2 runs at 2us/tick and interrupts every 512us (prescaler 16, PR2 255).
#define TIMER2_TICK_US		2
#define TIMER2_OVERFLOW_US	512
#bit TIMER2_ON = getenv("bit:TMR2ON")

//LED SIG stays on while valid frames keep arriving (button held), and turns
//off this long after the last one. Same value as the library's default
//RF_MANTENIDO_TIME_OUT, but measured from the last valid frame.
#define LED_HOLD_MS			200
#define LED_HOLD_TICKS		((LED_HOLD_MS * 1000) / TIMER2_OVERFLOW_US)

//LED SIG lights only when the same code arrives again within this time of the
//previous frame (a real remote repeats its frame; receiver noise does not).
//Covers a 100 ms frame plus one lost frame.
#define LED_REPEAT_MAX_US	250000

//RX session: RF reception is off until the host sends a command (the identity
//query serves as keep-alive) and turns off again after this much silence, so
//the analyzer is quiet when no program is using it. TX works at any time.
#define SESSION_TIMEOUT_MS		5000
#define SESSION_TIMEOUT_TICKS	((int16)(((int32)SESSION_TIMEOUT_MS * 1000) / TIMER2_OVERFLOW_US))

//A partial serial command is discarded after this much silence (~20 ms), so a
//lost byte cannot shift the next command.
#define UART_IDLE_TIMEOUT_TICKS	40

//config comunicacion
//#use rs232(baud=115200, UART1)
#use rs232(baud=250000, xmit=P_TX_TTL, rcv=P_RX_TTL, ERRORS)

volatile int1 flagRecepcionOK = FALSE;
volatile int32 VueltasTimer2 = 0;
volatile int16 LedHoldTicks = 0;		//counts down in the Timer2 ISR
volatile int1 flagLedRx = FALSE;		//TRUE while LedHoldTicks has not expired
volatile int8 UartIdleTicks = 0;		//Timer2 overflows since the last UART byte
volatile int16 SessionTicks = 0;		//counts down in the Timer2 ISR
volatile int1 flagSession = FALSE;		//TRUE while the host keeps sending commands
int1 RfListening = FALSE;				//RF receive interrupts enabled
int32 LastRFCode = 0;					//previous code, for the LED repeat check
int32 TiempoEntreRecepciones = 0;
int1 HasPreviousRFFrame = FALSE;

char RxBuff[RX_BUFF_LEN];
int8 RxIndex = 0;

#include "rf_library/rf_remotes.h"
//Shortest frame accepted on receive (pulses under 12000/128 = 94 us are dropped).
//Below the library default of 16 ms so that 16 ms remotes, including the old
//library presets (15.7 ms) and pulses shortened by the receiver, still decode.
//It lets receiver noise through as one-off random codes; the host filters them
//(listen --min-repeats, default 2 identical consecutive frames).
#define RF_TRAMA_MINIMA		12
//V4 also decodes fast frames whose short pulses the receiver merges (a WS580
//does it under 26 ms). The receiver is a plug-in module: it could be any.
#define RF_DECODE_V4
#include "rf_library/rf_rx.c"
#define RF_TX_NO_LEGACY		//only RF_TX_Send() is used
#include "rf_library/rf_tx.c"

rfRemote Recibido;		//direccion rf recibida
rfRemote Transmision;	//direccion RF a enviar

#include "funciones.c"
#include "interrupts.c"

#endif	/* PROJECT_H */

