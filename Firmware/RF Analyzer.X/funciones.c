void config(void);
void RF2TTL(void);
void TTL2RF(void);
void SendDeviceInfo(void);
void SendTxAck(int8 FrameMs, int8 Reps, int8 Status);
void TX_FreeTiming(rfRemote Data, int8 FrameMs, int8 Reps);
int1 IsValidFrameMs(int8 FrameMs);
int32 GetAndRestartInterFrameTime(void);

void config(void){
	setup_wdt(WDT_OFF);						//configuracion wdt
	//setup_timer_0(T0_INTERNAL|T0_DIV_128);	//overflow cada 1.024mS
	//setup_timer_1(T1_INTERNAL|T1_DIV_BY_8);	//usado para RF
	setup_timer_2(T2_DIV_BY_16,255,1);		//2us/tick, overflow every 512us
	setup_dac(DAC_OFF);						//configura DAC
	setup_adc(ADC_OFF);						//configura ADC
	setup_ccp1(CCP_OFF);
	setup_spi(FALSE);						//configura SPI
	//setup_comparator(NC_NC);				//comparador apagado
	setup_vref(FALSE);						//no se usa voltaje de referencia
	setup_uart(TRUE);
	
	enable_interrupts(INT_TIMER2);			//se encarga de los time out de pulsacion y respuesta COM
	enable_interrupts(INT_RDA);

	setup_oscillator(OSC_8MHZ|OSC_PLL_ON);	//configura oscilador interno
	port_a_pullups(WPU_A);
	set_tris_a(TRIS_A);
	
	EncenderRF();		//inicializo RF IN
	
	LED = APAGADO;
}

//Returns microseconds since the previous call and atomically restarts Timer2.
int32 GetAndRestartInterFrameTime(void){
int32 Overflows;
int8 TimerValue;

	disable_interrupts(INT_TIMER2);
	TIMER2_ON = FALSE;	//stop the counter so no overflow can race the snapshot
	Overflows = VueltasTimer2;
	TimerValue = get_timer2();

	//Account for an overflow that occurred just before the interrupt was masked.
	if(interrupt_active(INT_TIMER2)){
		Overflows++;
		TimerValue = get_timer2();
	}

	VueltasTimer2 = 0;
	set_timer2(0);
	clear_interrupt(INT_TIMER2);
	TIMER2_ON = TRUE;
	enable_interrupts(INT_TIMER2);

	return((Overflows * TIMER2_OVERFLOW_US) + ((int32)TimerValue * TIMER2_TICK_US));
}

void RF2TTL(void){
char TxBuff[TX_BUFF_LEN];

	int32 DataFrameTime = GetRFTime();
	int32 TER = 0;
	if((HasPreviousRFFrame == TRUE) && (TiempoEntreRecepciones > DataFrameTime)){
		TER = TiempoEntreRecepciones - DataFrameTime;
	}
	HasPreviousRFFrame = TRUE;
	
	//comienzo de cadena
	TxBuff[0] = HEADER1;			//cabecera
	TxBuff[1] = HEADER2;			//cabecera

	//envio recibido por RF
	TxBuff[2] = Recibido.Bytes.Hi;	//byte high
	TxBuff[3] = Recibido.Bytes.Mi;	//byte mid
	TxBuff[4] = Recibido.Bytes.Lo;	//byte low

	//envio duracion de los pulsos
	TxBuff[5] = DataFrameTime>>24;	//hi
	TxBuff[6] = DataFrameTime>>16;	//mi hi
	TxBuff[7] = DataFrameTime>>8;	//mi lo
	TxBuff[8] = DataFrameTime;		//lo

	//envio tiempo entre recepciones
	TxBuff[9] = TER>>24;			//hi
	TxBuff[10] = TER>>16;			//mi hi
	TxBuff[11] = TER>>8;			//mi lo
	TxBuff[12] = TER;				//lo
	
	for(int8 x = 0; x < TX_BUFF_LEN; x++){
		putc(TxBuff[x]);
	}

}

//Replies to the side-effect-free discovery command using the existing 13-byte
//device-to-host frame length, so legacy stream readers remain aligned.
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

	for(int8 x = 0; x < TX_BUFF_LEN; x++){
		putc(Info[x]);
	}
}

//Sent after every TX command (accepted or rejected) so the host knows when the
//RF burst has finished. Same 13-byte length as an RX report.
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

	for(int8 x = 0; x < TX_BUFF_LEN; x++){
		putc(Ack[x]);
	}
}

int1 IsValidFrameMs(int8 FrameMs){
	return((FrameMs >= TX_FRAME_MS_MIN) && (FrameMs <= TX_FRAME_MS_MAX));
}

//Same delay correction the library uses for its presets: about 2.3% of each
//duration plus a fixed call overhead. With FrameMs = 64 the result is within
//a few us of TX_64mS. Pending: check against a logic analyzer.
#define FREE_TX_OVERHEAD_US	6
int16 CompensatedDelay(int32 Microseconds){
	return((int16)(Microseconds - ((Microseconds * 3) / 128) - FREE_TX_OVERHEAD_US));
}

//PT2262-style frame of any length: 128 short units per frame
//(24 bits x 4 units + sync of 32 units). Short unit = FrameMs * 1000 / 128 us.
//Starts with a sync so the receiver locks onto the very first frame.
void TX_FreeTiming(rfRemote Data, int8 FrameMs, int8 Reps){
int16 ShortHigh, ShortLow, LongHigh, LongLow, SyncLow;
int32 Unit;
int8 x, y;

	Unit = ((int32)FrameMs * 125) / 16;		//FrameMs * 1000 / 128
	ShortHigh = CompensatedDelay(Unit);
	ShortLow = CompensatedDelay(Unit);
	LongHigh = CompensatedDelay(Unit * 3);
	LongLow = CompensatedDelay(Unit * 3);
	SyncLow = CompensatedDelay(Unit * 31);

	RF_TX = 1;								//leading sync
	delay_us(ShortHigh);
	RF_TX = 0;
	delay_us(SyncLow);

	for(x = 0; x < Reps; x++){
		for(y = 0; y < 24; y++){
			RF_TX = 1;
			if(Data.Bits[y] == 0){			//CERO: short high, long low
				delay_us(ShortHigh);
				RF_TX = 0;
				delay_us(LongLow);
			}
			else{							//UNO: long high, short low
				delay_us(LongHigh);
				RF_TX = 0;
				delay_us(ShortLow);
			}
		}
		RF_TX = 1;							//SYNC: short high, very long low
		delay_us(ShortHigh);
		RF_TX = 0;
		delay_us(SyncLow);
	}
}

void TTL2RF(void){
int8 FrameMs, NumPulses;

	//Copy a complete command before allowing the UART ISR to receive another.
	disable_interrupts(INT_RDA);
	Transmision.Bytes.Hi = RxBuff[2];
	Transmision.Bytes.Mi = RxBuff[3];
	Transmision.Bytes.Lo = RxBuff[4];
	FrameMs = RxBuff[5];
	NumPulses = RxBuff[6];
	flagRecepcionOK = FALSE;
	enable_interrupts(INT_RDA);

	if((Transmision.Bytes.Hi == DEVICE_ID_HI) &&
		(Transmision.Bytes.Mi == DEVICE_ID_MI) &&
		(Transmision.Bytes.Lo == DEVICE_ID_LO) &&
		(FrameMs == 0) && (NumPulses == 0)){
		SendDeviceInfo();
		return;
	}

	//Reject malformed commands and say so, instead of staying silent.
	if((NumPulses == 0) || (IsValidFrameMs(FrameMs) == FALSE)){
		SendTxAck(FrameMs, NumPulses, TX_STATUS_REJECTED);
		return;
	}

	LED = ENCENDIDO;
	ApagarRF();

	//The calibrated RF delays assume that no ISR stretches an individual pulse.
	disable_interrupts(GLOBAL);

	//Presets: the library routines end each frame with a sync, so a leading
	//sync is sent here for the receiver to lock onto the first frame.
	if(FrameMs == 16){
		Sync_16mS();
		TX_16mS(Transmision, NumPulses);
	}
	else if(FrameMs == 32){
		Sync_32mS();
		TX_32mS(Transmision, NumPulses);
	}
	else if(FrameMs == 48){
		Sync_48mS();
		TX_48mS(Transmision, NumPulses);
	}
	else if(FrameMs == 64){
		Sync_64mS();
		TX_64mS(Transmision, NumPulses);
	}
	else{
		TX_FreeTiming(Transmision, FrameMs, NumPulses);
	}

	RF_TX = 0;
	GetAndRestartInterFrameTime();
	HasPreviousRFFrame = FALSE;
	while(kbhit()){
		getc();		//drain stale bytes and recover OERR after a blocking RF burst
	}
	RxIndex = 0;
	UartIdleTicks = 0;
	LedHoldTicks = 0;
	flagLedRx = FALSE;
	clear_interrupt(INT_RDA);
	EncenderRF();
	LED = APAGADO;

	SendTxAck(FrameMs, NumPulses, TX_STATUS_OK);
}
