#include "project.h"

void main() {
	config();

	do{
		
		/* envia por SERIAL la informacion recibida por RF */
		if(DataReady() == TRUE){	//comprueba si la trama esta completa
			TiempoEntreRecepciones = GetAndRestartInterFrameTime();
			
			Recibido.Completo = rfBuffer.Completo;

			RF2TTL();

			//LED SIG on while frames keep arriving; Timer2 turns it off.
			disable_interrupts(INT_TIMER2);
			LedHoldTicks = LED_HOLD_TICKS;
			flagLedRx = TRUE;
			enable_interrupts(INT_TIMER2);
		}

		/* envia por RF la informacion recibida por SERIAL */
		if(flagRecepcionOK == TRUE){
			TTL2RF();
		}

		LED = flagLedRx;
	}while(TRUE);
}
