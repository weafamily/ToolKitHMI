/******************************************************************************
COPYRIGHT 2012   : ATECH
Project          :
Source File Name : hwa_outputs_cfg.h
Group            : SoftWare Team
Author           :
Date First Issued: 09/05/2012
********************************Documentation**********************************
Purpose -  This file contain all pre build configurable parameters as well as
macro defines.
********************************RevisionHistory********************************
_______________________________________________________________________________
Date : MM/DD/YY    Release        Changes Description                  Author
Date : 11/20/2012    1.0

******************************************************************************/

#ifndef hwa_outputs_Cfg_h
#define hwa_outputs_Cfg_h

/* #include */
#include "system.h"

/* #define */

#define MCU_OUT 0x00
#define LSD_OUT 0x01
#define PWM_OUT 0x02
#define HSD_OUT 0x03
#define SN74HC595_OUT 0x04
#define TMM872x_OUT 0x05
#define SA5290x_OUT 0x06
#define SA521xxhhp_OUT      0x07
#define SA521xxhhp_PWM_OUT  0x08
#define TMM8512_OUT      0x09
#define TMM8512_PWM_OUT  0x10
#define YTM32_DIGITAL_OUT   0x11
#define YTM32_PWM_OUT 		0x12


#define TLE9210X_LOW        0
#define TLE9210X_HIGH       1
#define TLE9210X_PWM_HIGH   254
#define TLE9210X_HIGHZ      255

#define PWM_ON 100
#define PWM_OFF 0

#define SO_INVALID_OUT 0xFF

/* typedef */

typedef enum 
{
   DRV8243_CHANNEL0 = 0,
   DRV8243_CHANNEL1,
   NUM_OF_CHANNEL
}DRV8243_CHANNEL_E;

typedef enum
{
    DRV8243_SEL_1 = 0,
    DRV8243_SEL_2,
    NUM_OF_SEL
}DRV8243_SEL_E;
 

typedef enum
{
    L99PWM_CHANNELA = 0,
    L99PWM_CHANNELB,
    NUM_OF_PWM
}L99PWM_E;

typedef enum
{
    PWMD_0 = 0,
    PWMD_1,
    NUM_OF_PWMD
} PWMD_ENUM;

typedef struct _DOUT_CONFIG_STRUCT
{
    UINT8 u8_outputIndex;
    UINT8 u8_outputType;
    UINT8 u8_grpName; // only for 74HC595 output
    UINT8 u8_portName;
    UINT8 u8_pinIndex; // lsd will use as lsdIdx
    UINT8 u8_activeLevel;
} DOUT_CONFIG_STRUCT;

/*********** OUTPUTS_ENUM *******************/
typedef enum
{
    //CS_HB_1, SA52122x
	SO_CHARGE_LED_R_OUT,//J5-36
	SO_CHARGE_LED_G_OUT,//J5-38
	SO_CHARGE_LED_B_OUT,//J5-37
	SO_HALL_PWR_OUT,//J5-25, J5-35
	SO_L_Smart_Driving_Little_Blue_LIGHT_OUT,			//J4-35  
	SO_R_Smart_Driving_Little_Blue_LIGHT_OUT,			//J4-36    
	SO_HB_RES_3_OUT,			//J6-27 
	SO_HB_RES_6_OUT,			//J6-17
	SO_HB_RES_8_OUT,			//
	SO_HB_RES_4_OUT,			//J6-23 		 
	SO_HB_RES_5_OUT,			//J6-16
	SO_HB_RES_7_OUT,			//J6-24   

    //CS_HB_2, TMM8512
    SO_HB_RES_9_OUT,            //J6-20
    SO_HB_RES_10_OUT,           //J6-25
    SO_HB_RES_11_OUT,           //J6-12
    SO_HB_RES_12_OUT,			//J6-15  
	SO_HB_RES_13_OUT,			//J6-21 	 
	SO_HB_RES_14_OUT,			//J6-22	 
	SO_HB_RES_15_OUT,			//J6-13
	SO_HB_RES_16_OUT,			//J6-18  
	SO_HB_RES_17_OUT,			//J6-14  
	SO_HB_RES_19_OUT,			//J6-11	
    SO_HB_RES_18_OUT,           //J6-19 
    SO_HB_RES_20_OUT,			//J6-26

    //CS_92108_1 SA52918x 
    SO_LR_WIN_UP_OUT,			//J3-20  
    SO_LR_WIN_DOWN_OUT,			//J3-21  
    SO_LR_DOOR_LOCK_OUT,		//J3-3   
    SO_LR_DOOR_UNLOCK_OUT,		//J3-12  
    SO_CHARGING_FLAP_UNLOCK_OUT,//J3-2   
    SO_CHARGING_FLAP_LOCK_OUT,	//J3-1   
    SO_RR_DOOR_UNLOCK_OUT,		//J3-11  
    SO_RR_DOOR_LOCK_OUT,		//J3-10  
    
    //CS_92108_2 TMI872x 
    SO_RR_WIN_UP_OUT,	        //J2-20   
    SO_RR_WIN_DOWN_OUT,	        //J2-21  
    SO_FUEL_CAP_LOCK_OUT,		//J2-14  
    SO_FUEL_CAP_UNLOCK_OUT,		//J2-13  
    SO_DOWN_TRUNK_RESET_2_OUT,	//J2-12  
    SO_DOWN_TRUNK_LATCH_2_OUT,	//J2-10  
    SO_R_WIPER_LOW_SPEED_OUT,   //J2-11  
    SO_HSD_RES1_OUT,	        //J2-1   

    //CS_92108_3 TMI872x
    SO_ACCELERATOR_PEDAL_IN_OUT,	     //J5-49  
    SO_ACCELERATOR_PEDAL_OUT_OUT,	     //J5-50  
    SO_UP_TRUNK_LATCH_OUT,	             //J5-51  
    SO_UP_TRUNK_RESET_OUT,	             //J5-52  
    SO_DOWN_TRUNK_N_OUT,			 	 //J5-43  
	SO_DOWN_TRUNK_P_OUT,				 //J5-47  
	SO_TOWBAR_P_OUT,					 //J5-41  
	SO_TOWBAR_N_OUT,					 //J5-45  

    //CS_92108_4, SA52918x 
	SO_UP_TRUNK_L_POLES_P_OUT,			 //J3-24 
	SO_UP_TRUNK_L_POLES_N_OUT,			 //J3-23 	
	SO_RL_HEADREST_P_OUT,				 //J3-13 
	SO_RL_HEADREST_N_OUT,				 //J3-14 
	SO_RR_SEAT_BACKREST_ADJUST_F_OUT,	 //J3-15 
	SO_RR_SEAT_BACKREST_ADJUST_B_OUT,	 //J3-16
	SO_RL_SEAT_CUSHION_ADJUST_F_OUT,	 //J3-18  
	SO_RL_SEAT_CUSHION_ADJUST_B_OUT,	 //J3-9  

    //CS_92108_5 SA52918x 
    SO_UP_TRUNK_R_POLES_N_OUT,			 //J2-24 
	SO_UP_TRUNK_R_POLES_P_OUT,			 //J2-23 
	SO_RR_HEADREST_P_OUT,				 //J3-5  
	SO_RR_HEADREST_N_OUT,				 //J3-4	 
	SO_RL_SEAT_BACKREST_ADJUST_F_OUT,    //J3-17	 
	SO_RL_SEAT_BACKREST_ADJUST_B_OUT,    //J3-8	 
	SO_RR_SEAT_CUSHION_ADJUST_F_OUT,	 //J3-7  
	SO_RR_SEAT_CUSHION_ADJUST_B_OUT,	 //J3-6 
	

	//CS_92108_6 SA52918x 
	SO_BRAKE_PEDAL_IN_OUT,				 //J1-21	
	SO_BRAKE_PEDAL_OUT_OUT,				 //J1-20	 
	SO_R_CHILD_LOCK_UNLOCK_OUT,			 //J2-6
	SO_R_CHILD_LOCK_LOCK_OUT,			 //J2-16
	SO_DOWN_TRUNK_RESET_2_R_OUT,	     //J2-5
	SO_DOWN_TRUNK_RESET_1_L_OUT,	     //J2-15 
	SO_L_CHILD_LOCK_UNLOCK_OUT,			 //J2-3
	SO_L_CHILD_LOCK_LOCK_OUT,			 //J2-4

	//CS_92108_7 TMI872x 
	SO_HB_RES2_P_OUT,					 //J6-2       
	SO_HB_RES2_N_OUT,					 //J6-1  
	SO_HB_RES3_P_OUT,					 //J6-4  
	SO_HB_RES3_N_OUT,					 //J6-3  
	SO_HB_RES4_P_OUT,					 //J6-8  
	SO_HB_RES4_N_OUT,					 //J6-7  
	SO_HB_RES5_P_OUT,					 //J6-10 
	SO_HB_RES5_N_OUT,					 //J6-9 

	//CS_HSD_1 VBAT7 
	SO_LR_POS_LAMP_OUT,					 //J2-9    
	SO_RR_POS_LAMP_OUT,					 //J2-18 
	SO_L_BRAKE_LIGHT_OUT,				 //J2-8  
	SO_R_BRAKE_LIGHT_OUT,				 //J2-17  

	//CS_HSD_2 VBAT9  
	SO_L_REVERSE_LIGHT_OUT,				 //J1-11 
	SO_R_REVERSE_LIGHT_OUT,				 //J1-13 
	SO_LR_TURN_LIGHT_OUT,				 //J1-12 
	SO_RR_TURN_LIGHT_OUT,				 //J1-14 

    //CS_HSD_3
    SO_ACCELERATOR_PEDAL_CARPET_LAMP_OUT,//J5-29 
    SO_BRAKE_PEDAL_CARPET_LAMP_OUT,		 //J5-40 
    SO_TRUNK_LAMP_OUT,					 //J5-30 
    SO_LICENSE_LAMP_OUT,				 //J5-39 
    SO_HSD_RESERVED_1_OUT,				 //

    //CS_HSD_4
	SO_HIGH_BRAKE_LIGHT_OUT,			//J1-4   
	SO_TOWBAR_BRAKE_LIGHT_OUT,			//J1-6	 
	SO_LR_FOG_OUT,						//J1-3   
	SO_RR_FOG_OUT,						//J1-5	 
	SO_TOWBAR_REVERSE_LIGHT_OUT,		//J1-2	 

    //CS_HSD_5
	SO_TOWBAR_L_TURN_LIGHT_OUT,			//J1-16  
	SO_TOWBAR_L_POS_LAMP_OUT,			//J1-17  
	SO_TOWBAR_R_POS_LAMP_OUT,			//J1-7   
	SO_TOWBAR_R_TURN_LIGHT_OUT,			//J1-8   
	SO_TOWBAR_R_FOG_OUT,				//J1-15  

    //MCU
    SO_MCU_PWM_1_OUT,
	SO_MCU_PWM_2_OUT,
	SO_MCU_PWM_3_OUT,
	SO_MCU_PWM_4_OUT,
	SO_MCU_PWM_5_OUT,
	SO_MCU_PWM_6_OUT,
	SO_MCU_PWM_7_OUT,
	SO_MCU_PWM_8_OUT,
	SO_MCU_PWM_9_OUT,
	SO_MCU_PWM_10_OUT,
	SO_MCU_PWM_11_OUT,
	SO_MCU_PWM_12_OUT,
	SO_MCU_PWM_13_OUT,
	SO_MCU_PWM_14_OUT,
	SO_MCU_PWM_15_OUT,	
	SO_MCU_PWM_23_OUT,
	SO_MCU_PWM_24_OUT,	
	SO_MCU_PWM_25_OUT,
	SO_MCU_PWM_26_OUT,
	SO_MCU_PWM_27_OUT,
	SO_MCU_PWM_28_OUT,
	SO_MCU_PWM_16_OUT,
	SO_MCU_PWM_17_OUT,
	SO_MCU_PWM_21_OUT,
	SO_MCU_PWM_18_OUT,
	SO_MCU_PWM_19_OUT,
	SO_MCU_PWM_20_OUT,
	SO_MCU_PWM_22_OUT,
	SO_HSD_CLK_5V_OUT,
	SO_RL_SEAT_CUSHION_VENT_OUT,//P4.10, J5-33
	SO_RR_SEAT_CUSHION_VENT_OUT,//P6.8,  J5-32
	SO_RL_SEAT_BACKREST_VENT_OUT,//P6.7, J5-34
	SO_RR_SEAT_BACKREST_VENT_OUT,//P6.6, J5-31
	SO_BACKUP_SW_OUT,//P17.6
    SO_RST_HSD_1_OUT,//AP0.15
    SO_U2A_RST_YUNTU_OUT,//P2.0
	SO_LR_WIN_AC_OUT,//P3.5
	SO_RR_WIN_AC_OUT,//P6.13	
    //SLAVE
    //D_O
    SO_R_WIN_HEAT_RELAY_OUT,      //PTE_5, J4-60
	SO_RL_SEAT_BACKREST_HEAT_OUT, //PTE_4, J1-9
	SO_LSD_RES1_OUT,              //PTE_7, J4-59
	SO_LSD_RES3_OUT,     //PTB_12, J6-28
	SO_LSD_RES2_OUT,     //PTD_4,  J6-29
	SO_POWER_5V_EN_OUT,  //PTD_2
	SO_H_B_RES2_OUT,     //PTA_3,  J6-31
	SO_H_B_RES1_OUT,     //PTA_2,  J6-30	
    
	SO_RL_SEAT_CUSHION_HEAT_OUT,   //PTD_16    ,J1-1
	SO_RM_SEAT_CUSHION_HEAT_OUT,   //PTD_15	   ,J1-18
	SO_RR_SEAT_BACKREST_HEAT_OUT,  //PTE_9     ,J1-10
	SO_RR_SEAT_CUSHION_HEAT_OUT,   //PTC_3     ,J2-7
	
	//PWM_O
	SO_MCU_PWM_7100_1_OUT,         //PTD_3
	
    NUM_OF_OUTPUTS
} OUTPUTS_ENUM;

/* Class definitions */

/* static variables */

/* Function prototypes */


extern const DOUT_CONFIG_STRUCT c_s_DOUT_CONFIG[NUM_OF_OUTPUTS];


/*****************************************************************************/
#endif
/*************************end of hwa_outputs_cfg.h********************************/

/******************************************************************************
 Revision Notes:

For each change to this file, be sure to record:
1. Who made the change and when the change was made.
2. Why the change was made and the intended result.

  Date     By     Reason For Change
mm/dd/yy  XXX     -----------------


******************************************************************************/


