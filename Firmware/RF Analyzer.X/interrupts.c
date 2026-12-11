#int_RDA
void UartInt(void){
	char ReceivedByte;

	while(kbhit()){			//si hay algo pendiente de recibir
		ReceivedByte = getc();	//also clears UART errors because #use rs232 has ERRORS
		UartIdleTicks = 0;

		//A pending command owns RxBuff until main has copied it. Drop any later
		//bytes rather than silently corrupting the command being transmitted.
		if(flagRecepcionOK == TRUE){
			continue;
		}

		if(RxIndex == 0){
			if(ReceivedByte == HEADER1){
				RxBuff[0] = ReceivedByte;
				RxIndex = 1;
			}
		}
		else if(RxIndex == 1){
			if(ReceivedByte == HEADER2){
				RxBuff[1] = ReceivedByte;
				RxIndex = 2;
			}
			else if(ReceivedByte != HEADER1){
				RxIndex = 0;
			}
		}
		else{
			RxBuff[RxIndex] = ReceivedByte;
			RxIndex++;
		}

		if(RxIndex == RX_BUFF_LEN){
			RxIndex = 0;
			flagRecepcionOK = TRUE;

			//Any complete command keeps the RX session open.
			SessionTicks = SESSION_TIMEOUT_TICKS;
			flagSession = TRUE;
		}
	}
}

#int_TIMER2
void timer2_isr(void){
	VueltasTimer2++;

	//LED SIG: turn off LED_HOLD_MS after the last valid RF frame.
	if(LedHoldTicks != 0){
		LedHoldTicks--;
		if(LedHoldTicks == 0){
			flagLedRx = FALSE;
		}
	}

	//RX session: close it after SESSION_TIMEOUT_MS without host commands.
	if(SessionTicks != 0){
		SessionTicks--;
		if(SessionTicks == 0){
			flagSession = FALSE;
		}
	}

	//Discard a partial serial command after ~20 ms of silence. Both ISRs run
	//from the same dispatcher, so RxIndex cannot change under our feet here.
	if(RxIndex != 0){
		UartIdleTicks++;
		if(UartIdleTicks >= UART_IDLE_TIMEOUT_TICKS){
			RxIndex = 0;
			UartIdleTicks = 0;
		}
	}
}
