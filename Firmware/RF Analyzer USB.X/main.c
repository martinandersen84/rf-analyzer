/*
 * File:   main.c
 * Author: IDEAA Lab
 *
 * RF Analyzer USB (PIC16F1455, HID o CDC). Misma logica que el firmware 1.4 con CH340:
 *  - recibe RF solo mientras el PC le manda ordenes (sesion de 5 s);
 *  - emite con RF_TX_Send() y confirma cada emision (TX ack);
 *  - responde a la consulta de identidad.
 * Ademas:
 *  - FF 55 52 46 41 FF 42 entra en el bootloader HID (para actualizar);
 *  - SYNC pulsado 2 s tambien entra en el bootloader (recuperacion);
 *  - LED WS2812 de estado (ver LedColor()).
 */

#include "project.h"

void config(void);
void ProcessUsbInput(void);
void ParseByte(char c);
#if RFA_HID
void HidFlush(void);
#endif
void HandleCommand(void);
void RF2USB(void);
void SendDeviceInfo(void);
void SendTxAck(int8 FrameMs, int8 Reps, int8 Status);
int1 SendFrame(char *Frame);
void StartListening(void);
void StopListening(void);
void OpenSession(void);
void EnterBootloader(void);
void UpdateLed(void);

int8 LedState = 0;				//ultimo estado pintado en el LED (ver UpdateLed)
int32 GetAndRestartInterFrameTime(void);

#int_TIMER2
void timer2_isr(void){
	VueltasTimer2++;

	if(++SlowTasksTicks >= SLOW_TASKS_TICKS){
		SlowTasksTicks = 0;
		flagSlowTasks = TRUE;
	}

	if(LedHoldTicks != 0){
		LedHoldTicks--;
		if(LedHoldTicks == 0){
			flagLedRx = FALSE;
		}
	}

	if(SessionTicks != 0){
		SessionTicks--;
		if(SessionTicks == 0){
			flagSession = FALSE;
		}
	}

	if(CmdIdleTicks != 255){
		CmdIdleTicks++;
	}

	if(BTN_SYNC == 0){
		if(SyncHeldTicks != 0xFFFF) SyncHeldTicks++;
	}
	else{
		SyncHeldTicks = 0;
	}
}

void main(void){
	config();

	while(TRUE){
		//La libreria RF solo guarda el ultimo flanco: hay que llamar a DataReady()
		//antes del siguiente (~150 us con tramas de 20 ms). Por eso el RF se mira en
		//cada vuelta y el resto (USB, LED, SYNC) solo una vez por milisegundo.
		if((RfListening == TRUE) && (DataReady() == TRUE)){
			TiempoEntreRecepciones = GetAndRestartInterFrameTime();
			Recibido.Completo = rfBuffer.Completo;

			//LED solo con un codigo repetido (un mando de verdad), no con ruido
			if((HasPreviousRFFrame == TRUE) && (Recibido.Completo == LastRFCode) &&
			   (TiempoEntreRecepciones <= LED_REPEAT_MAX_US)){
				disable_interrupts(INT_TIMER2);
				LedHoldTicks = LED_HOLD_TICKS;
				flagLedRx = TRUE;
				enable_interrupts(INT_TIMER2);
			}
			LastRFCode = Recibido.Completo;

			RF2USB();
		}

		if(flagSlowTasks == FALSE){
			continue;
		}
		flagSlowTasks = FALSE;

		usb_task();
#if RFA_HID
		HidFlush();
#endif
		ProcessUsbInput();

		//recepcion RF solo mientras el PC mantiene la sesion
		if((flagSession == TRUE) && (RfListening == FALSE)){
			StartListening();
		}
		else if((flagSession == FALSE) && (RfListening == TRUE)){
			StopListening();
		}

		if(SyncHeldTicks >= SYNC_BOOT_TICKS){
			EnterBootloader();
		}

		UpdateLed();
	}
}

void config(void){
	setup_wdt(WDT_OFF);
	setup_adc(ADC_OFF);
	setup_dac(DAC_OFF);

	set_tris_a(TRIS_A);
	set_tris_c(TRIS_C);
	port_a_pullups(WPU_A);
	RF_TX = 0;
	output_low(PIN_C5);

	//12 MHz / 16 = 750 kHz (4/3 us), periodo 150 ticks = 200 us
	setup_timer_2(T2_DIV_BY_16, 149, 1);
	enable_interrupts(INT_TIMER2);
	enable_interrupts(GLOBAL);

	disable_interrupts(GLOBAL);
	ws_led0(0x10, 0, 0);			//rojo: esperando al USB
	enable_interrupts(GLOBAL);

	usb_init();						//la recepcion RF arranca con la primera orden del PC
}

//Devuelve los microsegundos desde la llamada anterior y reinicia la cuenta.
int32 GetAndRestartInterFrameTime(void){
	int32 Overflows;
	int8 TimerValue;

	disable_interrupts(INT_TIMER2);
	setup_timer_2(T2_DISABLED, 149, 1);
	Overflows = VueltasTimer2;
	TimerValue = get_timer2();
	if(interrupt_active(INT_TIMER2)){
		Overflows++;
		TimerValue = get_timer2();
	}
	VueltasTimer2 = 0;
	set_timer2(0);
	clear_interrupt(INT_TIMER2);
	setup_timer_2(T2_DIV_BY_16, 149, 1);
	enable_interrupts(INT_TIMER2);

	return((Overflows * TIMER2_OVERFLOW_US) + (((int16)TimerValue * 4) / 3));
}

//--- Ordenes del PC ----------------------------------------------------------------

void ProcessUsbInput(void){
#if RFA_HID
	int8 n, i;
#endif

	//una orden a medias se descarta tras 20 ms sin bytes
	if((RxIndex != 0) && (CmdIdleTicks >= CMD_IDLE_TIMEOUT_TICKS)){
		RxIndex = 0;
	}

#if RFA_HID
	if(usb_enumerated() && usb_kbhit(1)){
		usb_get_packet(1, HidRx, HID_REPORT_SIZE);
		n = HidRx[0];
		if(n > HID_PAYLOAD_MAX){
			n = HID_PAYLOAD_MAX;
		}
		for(i = 1; i <= n; i++){
			ParseByte(HidRx[i]);
		}
	}
#else
	while(usb_cdc_kbhit()){
		ParseByte(usb_cdc_getc());
	}
#endif
}

void ParseByte(char c){
		CmdIdleTicks = 0;

		if(RxIndex == 0){
			if(c == HEADER1){
				RxBuff[0] = c;
				RxIndex = 1;
			}
		}
		else if(RxIndex == 1){
			if(c == HEADER2){
				RxBuff[1] = c;
				RxIndex = 2;
			}
			else if(c != HEADER1){
				RxIndex = 0;
			}
		}
		else{
			RxBuff[RxIndex] = c;
			RxIndex++;
		}

		if(RxIndex == RX_BUFF_LEN){
			RxIndex = 0;
			OpenSession();
			HandleCommand();
		}
}

void OpenSession(void){
	disable_interrupts(INT_TIMER2);
	SessionTicks = SESSION_TIMEOUT_TICKS;
	flagSession = TRUE;
	enable_interrupts(INT_TIMER2);
}

void HandleCommand(void){
	int8 FrameMs = RxBuff[5];
	int8 NumPulses = RxBuff[6];

	Transmision.Bytes.Hi = RxBuff[2];
	Transmision.Bytes.Mi = RxBuff[3];
	Transmision.Bytes.Lo = RxBuff[4];

	if((Transmision.Bytes.Hi == DEVICE_ID_HI) &&
	   (Transmision.Bytes.Mi == DEVICE_ID_MI) &&
	   (Transmision.Bytes.Lo == DEVICE_ID_LO)){
		if((FrameMs == 0) && (NumPulses == 0)){
			SendDeviceInfo();
			return;
		}
		if((FrameMs == BOOT_CMD_1) && (NumPulses == BOOT_CMD_2)){
			EnterBootloader();		//no vuelve
		}
	}

	if((NumPulses == 0) || (FrameMs < TX_FRAME_MS_MIN) || (FrameMs > TX_FRAME_MS_MAX)){
		SendTxAck(FrameMs, NumPulses, TX_STATUS_REJECTED);
		return;
	}

	ApagarRF();
	disable_interrupts(GLOBAL);
	ws_led0(0x20, 0, 0x20);			//magenta: emitiendo

	//Los retardos calibrados de RF_TX_Send() necesitan las interrupciones apagadas.
	//Mientras tanto el modulo USB contesta NAK solo; el PC no pierde el dispositivo.
	RF_TX_Send(Transmision, (int32)FrameMs * 1000, NumPulses);
	RF_TX = 0;

	enable_interrupts(GLOBAL);
	LedState = 0xFF;				//el LED muestra magenta: que UpdateLed lo repinte
	GetAndRestartInterFrameTime();
	HasPreviousRFFrame = FALSE;
	disable_interrupts(INT_TIMER2);
	LedHoldTicks = 0;
	flagLedRx = FALSE;
	enable_interrupts(INT_TIMER2);
	OpenSession();					//la orden de emision tambien mantiene la sesion
	StartListening();

	SendTxAck(FrameMs, NumPulses, TX_STATUS_OK);
}

void EnterBootloader(void){
	disable_interrupts(GLOBAL);
	ws_led0(0, 0, 0);
	usb_detach();					//que el PC vea la desconexion antes del reinicio
	delay_ms(100);
	bl_req = BL_REQ_MAGIC;
	reset_cpu();
}

//--- Envio al PC ------------------------------------------------------------------

#if RFA_HID
//Manda el informe pendiente si el endpoint esta libre (el PC lo recoge cada 1 ms).
void HidFlush(void){
	if((HidTxLen == 0) || !usb_enumerated() || !usb_tbe(1)){
		return;
	}
	HidTx[0] = HidTxLen;
	if(usb_put_packet(1, HidTx, HID_REPORT_SIZE, USB_DTS_TOGGLE)){
		HidTxLen = 0;
	}
}

//Junta las tramas en el informe pendiente (hasta 4) y lo manda en cuanto se puede.
//Si el PC no lee (nadie tiene abierto el dispositivo), se descarta a los 50 ms.
int1 SendFrame(char *Frame){
	int16 Tries;
	int8 i;

	if(!usb_enumerated()){
		return(FALSE);
	}
	for(Tries = 0; (HidTxLen + TX_BUFF_LEN) > HID_PAYLOAD_MAX; Tries++){
		HidFlush();
		if(Tries >= 500){
			return(FALSE);
		}
		delay_us(100);
	}
	for(i = 0; i < TX_BUFF_LEN; i++){
		HidTx[1 + HidTxLen + i] = Frame[i];
	}
	HidTxLen += TX_BUFF_LEN;
	HidFlush();
	return(TRUE);
}
#else
//Envia una trama de 13 bytes en un solo paquete. Si el PC no lee el puerto
//(cerrado), se descarta a los 50 ms en vez de bloquear el programa.
int1 SendFrame(char *Frame){
	int16 Tries;

	if(!usb_enumerated()){
		return(FALSE);
	}
	for(Tries = 0; Tries < 500; Tries++){
		if(usb_cdc_putd(Frame, TX_BUFF_LEN)){
			return(TRUE);
		}
		delay_us(100);
	}
	return(FALSE);
}
#endif

void RF2USB(void){
	char Frame[TX_BUFF_LEN];
	int32 DataFrameTime = GetRFTime();
	int32 TER = 0;

	if((HasPreviousRFFrame == TRUE) && (TiempoEntreRecepciones > DataFrameTime)){
		TER = TiempoEntreRecepciones - DataFrameTime;
	}
	HasPreviousRFFrame = TRUE;

	Frame[0] = HEADER1;
	Frame[1] = HEADER2;
	Frame[2] = Recibido.Bytes.Hi;
	Frame[3] = Recibido.Bytes.Mi;
	Frame[4] = Recibido.Bytes.Lo;
	Frame[5] = DataFrameTime >> 24;
	Frame[6] = DataFrameTime >> 16;
	Frame[7] = DataFrameTime >> 8;
	Frame[8] = DataFrameTime;
	Frame[9] = TER >> 24;
	Frame[10] = TER >> 16;
	Frame[11] = TER >> 8;
	Frame[12] = TER;

	SendFrame(Frame);
}

void SendDeviceInfo(void){
	char Info[TX_BUFF_LEN];

	Info[0] = HEADER1;
	Info[1] = HEADER2;
	Info[2] = DEVICE_ID_HI;
	Info[3] = DEVICE_ID_MI;
	Info[4] = DEVICE_ID_LO;
	Info[5] = DEVICE_ID_HI;
	Info[6] = DEVICE_ID_MI;
	Info[7] = DEVICE_ID_LO;
	Info[8] = SERIAL_PROTOCOL_VERSION;
	Info[9] = 0;
	Info[10] = 0;
	Info[11] = 0;
	Info[12] = DEVICE_CAPABILITIES;

	SendFrame(Info);
}

void SendTxAck(int8 FrameMs, int8 Reps, int8 Status){
	char Ack[TX_BUFF_LEN];

	Ack[0] = HEADER1;
	Ack[1] = HEADER2;
	Ack[2] = DEVICE_ID_HI;
	Ack[3] = DEVICE_ID_MI;
	Ack[4] = DEVICE_ID_LO;
	Ack[5] = TX_ACK_MARKER_1;
	Ack[6] = TX_ACK_MARKER_2;
	Ack[7] = FrameMs;
	Ack[8] = Reps;
	Ack[9] = Transmision.Bytes.Hi;
	Ack[10] = Transmision.Bytes.Mi;
	Ack[11] = Transmision.Bytes.Lo;
	Ack[12] = Status;

	SendFrame(Ack);
}

//--- Recepcion RF ------------------------------------------------------------------

void StartListening(void){
	EncenderRF();
	GetAndRestartInterFrameTime();
	HasPreviousRFFrame = FALSE;
	RfListening = TRUE;
}

void StopListening(void){
	ApagarRF();
	RfListening = FALSE;
	disable_interrupts(INT_TIMER2);
	LedHoldTicks = 0;
	flagLedRx = FALSE;
	enable_interrupts(INT_TIMER2);
}

//--- LED de estado (WS2812, el primero de la tira) -----------------------------------
//  rojo     sin USB (o el PC aun no lo ha configurado)
//  ambar    USB listo, ningun programa conectado
//  verde    un programa lo esta usando (recibe RF)
//  cian     codigo RF repetido (un mando pulsado)
//  magenta  emitiendo
//  azul     bootloader (lo pone el bootloader)
#define LED_OFF_USB		0
#define LED_IDLE		1
#define LED_SESSION		2
#define LED_RF			3

void UpdateLed(void){
	int8 State;

	if(!usb_enumerated()){
		State = LED_OFF_USB;
	}
	else if(flagLedRx == TRUE){
		State = LED_RF;
	}
	else if(RfListening == TRUE){
		State = LED_SESSION;
	}
	else{
		State = LED_IDLE;
	}

	if(State == LedState){
		return;
	}
	LedState = State;

	//~150 us sin interrupciones; solo al cambiar de estado
	disable_interrupts(GLOBAL);
	switch(State){
		case LED_OFF_USB:	ws_led0(0x10, 0, 0);		break;
		case LED_IDLE:		ws_led0(0x10, 0x06, 0);		break;
		case LED_SESSION:	ws_led0(0, 0x10, 0);		break;
		default:			ws_led0(0, 0x30, 0x30);		break;
	}
	enable_interrupts(GLOBAL);
}
