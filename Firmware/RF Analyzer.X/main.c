#include "project.h"

void main() {
	config();

	do{
		/* RF reception only while the host keeps the session open */
		if((flagSession == TRUE) && (RfListening == FALSE)){
			StartListening();
		}
		else if((flagSession == FALSE) && (RfListening == TRUE)){
			StopListening();
		}

		/* envia por SERIAL la informacion recibida por RF */
		if((RfListening == TRUE) && (DataReady() == TRUE)){	//comprueba si la trama esta completa
			TiempoEntreRecepciones = GetAndRestartInterFrameTime();
			
			Recibido.Completo = rfBuffer.Completo;

			//LED SIG only for a repeated code (a real remote), not for noise.
			if((HasPreviousRFFrame == TRUE) && (Recibido.Completo == LastRFCode) &&
			   (TiempoEntreRecepciones <= LED_REPEAT_MAX_US)){
				disable_interrupts(INT_TIMER2);
				LedHoldTicks = LED_HOLD_TICKS;	//on while frames keep arriving; Timer2 turns it off
				flagLedRx = TRUE;
				enable_interrupts(INT_TIMER2);
			}
			LastRFCode = Recibido.Completo;

			RF2TTL();
		}

		/* envia por RF la informacion recibida por SERIAL */
		if(flagRecepcionOK == TRUE){
			TTL2RF();
		}

		LED = flagLedRx;
	}while(TRUE);
}
