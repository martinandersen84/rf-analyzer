/* 
 * File:   fuses.h
 * Author: Martin
 *
 * Created on 5 de febrero de 2025
 */

#ifndef FUSES_H
#define	FUSES_H

/* CONFIGURATION WORD 1 */

/* Oscillator Selection (FOSC <b 2-0>) */
//#FUSES LP			//Low-power crystal connected between OSC1 and OSC2 pins
//#FUSES XT			//Crystal/resonator connected between OSC1 and OSC2 pins
//#FUSES HS			//High-speed crystal/resonator connected between OSC1 and OSC2 pins
//#FUSES RC			//External RC circuit connected to CLKIN pin
#FUSES INTRC_IO		//I/O function on CLKIN pin
//#FUSES ECL		//External Clock, Low-Power mode (0-0.5 MHz): device clock supplied to CLKIN pin
//#FUSES ECM		//External Clock, Medium-Power mode (0.5-4 MHz): device clock supplied to CLKIN pin
//#FUSES ECH		//External Clock, High-Power mode (4-20 MHz): device clock supplied to CLKIN pin

/* Watchdog Timer Enable (WDTE <b 4-3>) */
#FUSES NOWDT		//WDT disabled
//#FUSES WDT_SW		//WDT controlled by software
//#FUSES WDT_NOSL	//WDT enabled while running and disabled in Sleep
//#FUSES WDT		//WDT enabled

/* Power-up Timer Enable (PWRTE <b 5>) */
#FUSES PUT			//PWRT enabled
//#FUSES NOPUT		//PWRT disabled

/* MCLR/VPPPin Function (MCLRE <b 6>) */
#FUSES NOMCLR		//MCLR/VPP pin function is digital input.
//#FUSES MCLR			//MCLR/VPP pin function is MCLR; Weak pull-up enabled.

/* Code Protection (CP <b 7>)*/
//#FUSES PROTECT		//Program memory code protection is enabled
#FUSES NOPROTECT	//Program memory code protection is disabled
		
/* Uninplemented <b 8> */

#if RELEASE == TRUE
//si es una version release protejo el codigo y la eeprom
#FUSES PROTECT
#warning "Version RELEASE"
#else
#warning "Version DEVELOP"
#endif

/* Brown-out Reset Enable (BOREN <b 10-9>) */
//#FUSES NOBROWNOUT		//BOR disabled
//#FUSES BROWNOUT_SW	//BOR controlled by software
//#FUSES BROWNOUT_NOSL	//BOR enabled during operation and disabled in Sleep
#FUSES BROWNOUT		//BOR enabled

/* Clock Out Enable (CLKOUTEN <11>) */
//#FUSES CLKOUT		//CLKOUT function is enabled on the CLKOUT pin
#FUSES NOCLKOUT		//CLKOUT function is disabled. I/O function on the CLKOUT pin.

/* Internal External Switchover (IESO <12>) */
#FUSES NOIESO		//Internal/External Switchover mode is disabled
//#FUSES IESO		//Internal/External Switchover mode is enabled

/* Fail-Safe Clock Monitor Enable (FCMEN <13>) */
#FUSES NOFCMEN		//Fail-Safe Clock Monitor is disabled
//#FUSES FCMEN		//Fail-Safe Clock Monitor is enabled

/* CONFIGURATION WORD 2 */

/* Flash Memory Self-Write Protection (WRT <1-0>) */
//#FUSES WRT		//000h to 1FFFh write-protected, no addresses may be modified
//#FUSES WRT_1000	//000h to 0FFFh write-protected, 1000h to 1FFFh may be modified
//#FUSES WRT_200	//000h to 01FFh write-protected, 0200h to 1FFFh may be modified
#FUSES NOWRT		//Write protection off

/* Uninplemented <3-2> */

/* CPU System Clock Selection (CPUDIV <5-4> */
//#FUSES CPUDIV6	//CPU system clock divided by 6
//#FUSES CPUDIV3	//CPU system clock divided by 3
//#FUSES CPUDIV2	//CPU system clock divided by 2
#FUSES NOCPUDIV	    //No CPU system clock divide

/* USB Low-Speed Clock Selection (USBLSCLK <6> */
#FUSES LS48MHZ	//USB Clock divide-by 8 (48 MHz system input clock expected)
//#FUSES LS24MHZ		//USB Clock divide-by 4 (24 MHz system input clock expected)

/* PLL Multiplier Selection (PLLMULT <7> */
//#FUSES PLL4X			//4x PLL Output Frequency is selected
#FUSES PLL3X			//3x PLL Output Frequency is selected

/* PLL Enable (PLLEN <8>) */
#FUSES PLLEN		//PLL is enabled
//#FUSES NOPLLEN	//PLL is disabled

/* Stack Overflow/Underflow Reset Enable (STVREN <9>) */
#FUSES NOSTVREN		//Stack Overflow or Underflow will not cause a Reset
//#FUSES STVREN		//Stack Overflow or Underflow will cause a Reset

/* Brown-out Reset Voltage Selection (BORV <10>) */
#FUSES BORV25		//Brown-out Reset voltage (Vbor), high trip point selected
//#FUSES BORV19		//Brown-out Reset voltage (Vbor), low trip point selected

/* Low-Power BOR Enable (LPBOR <11> */
//#FUSES LPBOR		//Low-Power Brown-out Reset is enabled
#FUSES NOLPBOR	//Low-Power Brown-out Reset is disabled

/* In-Circuit Debugger Mode (DEBUG <12>) */
//#FUSES DEBUG		//In-Circuit Debugger enabled, ICSPCLK and ICSPDAT are dedicated to the debugger
#FUSES NODEBUG		//In-Circuit Debugger disabled, ICSPCLK and ICSPDAT are general purpose I/O pins

/* Low-Voltage Programming Enable (LVP <13>) */
#FUSES NOLVP		//High-voltage on MCLRmust be used for programming
//#FUSES LVP		//Low-voltage programming enabled 

#endif	/* FUSES_H */

