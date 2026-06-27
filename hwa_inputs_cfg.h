/******************************************************************************
COPYRIGHT 2012   : ATECH
Project          :
Source File Name : hwa_inputs_cfg.h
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

#ifndef hwa_inputs_Cfg_h
#define hwa_inputs_Cfg_h

/* #include */
#include "system.h"
/* #define */

#define DEB_CYCLES 3 /* debounce_time = DEB_CYCLES x cycle_time */
#define DEB_LONGCYCLE 10

#define CRANK_INACTIVE_TIME 600

#define INPUT_INACTIVE_TIME 55 /* 1800@1s=30min */ //TBD
#define INPUT_INACTIVE_TIME_DIAGNOSTIC 1           /* 1@1s=1S */

//input port mask
#define NO_INPUT (0xFF)
#define SI_NO_INPUT NO_INPUT
#define AN_NOTVALID NO_INPUT
#define AN_INPUT_MAX (UINT8)0xFE
#define AN_DIO_IN (UINT8)0x80

//AD input state
#define NUM_OF_AN_INPUT_LEVEL 6
#define INPUT_INACTIVE 0xFF //1111,1111
#define INPUT0_ACTIVE 0xFE  //1111,1110
#define INPUT1_ACTIVE 0xFD  //1111,1101
#define INPUT2_ACTIVE 0xFB  //1111,1011
#define INPUT3_ACTIVE 0xF7  //1111,0111
#define INPUT4_ACTIVE 0xEF  //1110,1111
#define INPUT5_ACTIVE 0xDF  //1101,1111

typedef enum
{
    MUX_CH0,
    MUX_CH1,
    MUX_CH2,
    MUX_CH3,
    MUX_CH4,
    MUX_CH5,
    MUX_CH6,
    MUX_CH7,
    MUX_CH_NUM,
} MUX_CH;

#define AINTYPE_MUX_AN (0x00)       /* VBAT_SW Pull-Up */
#define AINTYPE_MUX_AN_VCCSW (0x01) /* VCC_SW Pull-Up */
#define AINTYPE_MUX_AN_OTHER (0x02) /* Other Pull-Up */
#define AINTYPE_MUX_DG (0x03)
#define AINTYPE_MCU_AN (0x04)       /* VBAT_SW Pull-Up */
#define AINTYPE_MCU_AN_VCCSW (0x05) /* VCC_SW Pull-Up */
#define AINTYPE_MCU_AN_OTHER (0x06) /* Other Pull-Up */
#define AINTYPE_MCU_DG (0x07)

/* typedef */
typedef struct _DIN_CONFIG_STRUCT
{
    UINT8 u8_inputIndex[8];
    UINT8 u8_lowActive[8];
    UINT8 u8_DINType;
    UINT8 u8_portName;
    UINT8 u8_runMask;
    UINT8 u8_sleepMask;
    UINT8 u8_regInfo;
} DIN_CONFIG_STRUCT;

typedef struct _AIN_CONFIG_STRUCT
{
    UINT8 u8_inputIndex[NUM_OF_AN_INPUT_LEVEL];
    UINT8 u8_AINInputLevel[NUM_OF_AN_INPUT_LEVEL];
    UINT8 u8_AINType;
    UINT8 u8_AINPort;
    UINT8 u8_AINCh;
    UINT8 u8_runMask;
    UINT8 u8_sleepMask;
} AIN_CONFIG_STRUCT;

/*******************/
typedef struct _MUX_CTRL_STRUCT
{
    UINT8 u8_portName_A;
    UINT8 u8_index_A;
    UINT8 u8_portName_B;
    UINT8 u8_index_B;
    UINT8 u8_portName_C;
    UINT8 u8_index_C;
    UINT8 u8_delayTimeUs;
} MUX_CTRL_STRUCT;

/*********** typedef DIN_ENUM **********/
typedef enum
{
    
    DioPort_P10_L,
    DioPort_P17_L,
    DioPort_P20_H,
//    DioPort_P21_L,
    DioPort_P22_L,
    DIN_MUX_4,
    DIN_MUX_5,
    DIN_MUX_6,
    DIN_MUX_7,
    
    NUM_OF_DIN //end
} DIN_ENUM;

/*********** typedef AIN_ENUM **********/
typedef enum
{
    AIN_MUX_1_CH0, 
    AIN_MUX_1_CH1,
    AIN_MUX_1_CH2,
    AIN_MUX_1_CH3,
    AIN_MUX_1_CH4,
    AIN_MUX_1_CH5,
    AIN_MUX_1_CH6,
    AIN_MUX_1_CH7,

    AIN_MUX_2_CH0,
    AIN_MUX_2_CH1,
    AIN_MUX_2_CH2,
    AIN_MUX_2_CH3,
    AIN_MUX_2_CH4, 
    AIN_MUX_2_CH5,
    AIN_MUX_2_CH6,
    AIN_MUX_2_CH7,

    AIN_MUX_3_CH0,
    AIN_MUX_3_CH1,
    AIN_MUX_3_CH2,
    AIN_MUX_3_CH3,
    AIN_MUX_3_CH4,
    AIN_MUX_3_CH5,
    AIN_MUX_3_CH6,
    AIN_MUX_3_CH7,

    AIN_MUX_4_CH0, 
    AIN_MUX_4_CH1,
    AIN_MUX_4_CH2,
    AIN_MUX_4_CH3,
    AIN_MUX_4_CH4,
    AIN_MUX_4_CH5,
    AIN_MUX_4_CH6,
    AIN_MUX_4_CH7,

    AIN_MUX_5_CH0,
    AIN_MUX_5_CH1,
    AIN_MUX_5_CH2, 
    AIN_MUX_5_CH3,
    AIN_MUX_5_CH4,
    AIN_MUX_5_CH5,
    AIN_MUX_5_CH6,
    AIN_MUX_5_CH7,
#if 0
    AIN_MUX_6_CH0,
    AIN_MUX_6_CH1,
    AIN_MUX_6_CH2,
    AIN_MUX_6_CH3,
    AIN_MUX_6_CH4, 
    AIN_MUX_6_CH5,
    AIN_MUX_6_CH6,
    AIN_MUX_6_CH7,
#endif
    AIN_MUX_7_CH0,
    AIN_MUX_7_CH1,
    AIN_MUX_7_CH2,
    AIN_MUX_7_CH3,
    AIN_MUX_7_CH4,
    AIN_MUX_7_CH5,
    AIN_MUX_7_CH6, 
    AIN_MUX_7_CH7,

    AIN_MUX_8_CH0,
    AIN_MUX_8_CH1,
    AIN_MUX_8_CH2,
    AIN_MUX_8_CH3,
    AIN_MUX_8_CH4,
    AIN_MUX_8_CH5,
    AIN_MUX_8_CH6,
    AIN_MUX_8_CH7,

    AIN_MUX_9_CH0,
    AIN_MUX_9_CH1,
    AIN_MUX_9_CH2,
    AIN_MUX_9_CH3,
    AIN_MUX_9_CH4, 
    AIN_MUX_9_CH5,
    AIN_MUX_9_CH6,
    AIN_MUX_9_CH7,
#if 0
    AIN_MUX_10_CH0,
    AIN_MUX_10_CH1,
    AIN_MUX_10_CH2,
    AIN_MUX_10_CH3,
    AIN_MUX_10_CH4,
    AIN_MUX_10_CH5,
    AIN_MUX_10_CH6, 
    AIN_MUX_10_CH7,

    AIN_MUX_11_CH0,
    AIN_MUX_11_CH1,
    AIN_MUX_11_CH2,
    AIN_MUX_11_CH3,
    AIN_MUX_11_CH4,
    AIN_MUX_11_CH5,
    AIN_MUX_11_CH6,
    AIN_MUX_11_CH7,
#endif
    AIN_MUX_12_CH0, 
    AIN_MUX_12_CH1,
    AIN_MUX_12_CH2,
    AIN_MUX_12_CH3,
    AIN_MUX_12_CH4,
    AIN_MUX_12_CH5,
    AIN_MUX_12_CH6,
    AIN_MUX_12_CH7,

    AIN_MUX_13_CH0,
    AIN_MUX_13_CH1,
    AIN_MUX_13_CH2,
    AIN_MUX_13_CH3,
    AIN_MUX_13_CH4,
    AIN_MUX_13_CH5,
    AIN_MUX_13_CH6,
    AIN_MUX_13_CH7,

    AIN_MUX_14_CH0,
    AIN_MUX_14_CH1,
    AIN_MUX_14_CH2,
    AIN_MUX_14_CH3,
    AIN_MUX_14_CH4,
    AIN_MUX_14_CH5,
    AIN_MUX_14_CH6,
    AIN_MUX_14_CH7,


    NUM_OF_AIN_MUX //end
    
} AIN_ENUM;

typedef enum
{
	/*Slave Configuration*/ 

	AIN_MCU_SLAVE_COUNT_AN,

	/*MCU Configuration*/
    //AP0
    //AP0.0
//    AIN_RR_WIN_DIAG_AN,
//    AIN_LR_WIN_AC_AN,
//    AIN_LR_WIN_DIAG_AN,
//    AIN_RR_WIN_AC_AN,
	AIN_R_WIPER_LOW_SPEED_OUT_DIAG_AN=AIN_MCU_SLAVE_COUNT_AN,
    AIN_DOWN_TRUNK_RESET_1_L_OUT_DIAG_AN,
    //AP0.7
    AIN_VBAT_B_AN,
    AIN_R_CHILD_LOCK_LOCK_OUT_DIAG_AN,
    AIN_VBAT_B_EN,
    AIN_VBAT_VSP2_AN,
    AIN_CHARGING_FLAP_LOCK_OUT_DIAG_AN,
    AIN_RR_DOOR_LOCK_OUT_DIAG_AN,
    AIN_HSD_IS_2,
    //AP0.15
    //AP1
    //AP1.0
    AIN_HSD_IS_1, 
    AIN_HSD_IS_4, 
    //AP1.3
    //AP2
    //AP2.0
    //AP2.1
    AIN_UP_TRUNK_RESET_OUT_DIAG_AN,
    AIN_ACCELERATOR_PEDAL_OUT_OUT_DIAG_AN,
    AIN_HSD_IS_SYN_3,
    AIN_UP_TRUNK_L_POLES_OUT_DIAG_AN,
    AIN_RL_HEADREST_OUT_DIAG_AN,
    AIN_RR_SEAT_BACKREST_VENT_OUT_DIAG,
    AIN_RR_SEAT_CUSHION_VENT_OUT_DIAG,
    //AP2.9
    AIN_RR_SEAT_CUSHION_HEAT_NTC_IN_P,
    AIN_RL_SEAT_BACKREST_VENT_OUT_DIAG,
    AIN_HSD_IS_5,
    AIN_RR_SEAT_CUSHION_HEAT_NTC_IN_N,
    AIN_RL_SEAT_CUSHION_VENT_OUT_DIAG,
    AIN_HSD_IS_3,
    //AP3
    //AP3.0
    //AP3.1
    //AP3.2
    AIN_HSD_IS_SYN_5, 
    //AP4
    AIN_VBAT_AN,
    AIN_LR_DOOR_LOCK_OUT_DIAG_AN,
    //AP4.2
    AIN_VBAT_VSP1_AN,
    AIN_IGN_FB_IN,
	NUM_OF_AIN_MCU

} AN_MCU_ENUM;

#define NUM_OF_AIN ((UINT8)NUM_OF_AIN_MUX + (UINT8)NUM_OF_AIN_MCU)

/********************* AN_DIAG_ENUM ************************/

typedef enum
{
	/*0*/		AN_DIAG_TURN_R, //0 
	/*1*/		AN_DIAG_TURN_L, 
	/*2*/		AN_DIAG_LR_WIN_SW_IN,	//J4-18
	/*3*/		AN_DIAG_RR_WIN_SW_IN,	//J4-17
	/*4*/		AN_DIAG_RL_SEAT_CUSHION_HEAT_NTC_IN_N,	//J4-23
	/*5*/		AN_DIAG_RL_SEAT_BACKREST_HEAT_NTC_IN, //5  J4-20	
	/*6*/		AN_DIAG_RM_SEAT_CUSHION_HEAT_NTC_IN, //J4-43	
	/*7*/		AN_DIAG_RR_SEAT_CUSHION_HEAT_NTC_IN_N_IN,	//J4-24
	/*8*/		AN_DIAG_RR_SEAT_BACKREST_HEAT_NTC_IN,	//J4-45
	/*9*/		AN_DIAG_RL_SEAT_BACKREST_ADJUST_SW_IN,	//J4-49
	/*10*/		AN_DIAG_RR_SEAT_BACKREST_ADJUST_SW_IN, //10 J4-47
	/*11*/		AN_DIAG_FUEL_CAP_STA_ON_5V_IN,	//J4-46
	/*12*/		AN_DIAG_FUEL_CAP_STA_OFF_5V_IN,    //J4-50
	/*13*/		AN_DIAG_SUSPENSION_ADJUST_SW_IN,    //J4-22
	/*14*/		AN_DIAG_HSD_1_DIAG_AN,	
	/*15*/		AN_DIAG_HSD_2_DIAG_AN, //15	
	/*16*/		AN_DIAG_HSD_6_DIAG_AN, 
	/*17*/		AN_DIAG_HSD_9_DIAG_AN, 
	/*18*/		AN_DIAG_HSD_5_DIAG_AN,	
	/*19*/		AN_DIAG_LR_POS_LAMP_OUT,
	/*20*/		AN_DIAG_RR_POS_LAMP_OUT, //20	
	/*21*/		AN_DIAG_L_BRAKE_LIGHT_OUT,	
	/*22*/		AN_DIAG_R_BRAKE_LIGHT_OUT, 
	/*23*/		AN_DIAG_L_REVERSE_LIGHT_OUT, 
	/*24*/		AN_DIAG_R_REVERSE_LIGHT_OUT,	
	/*25*/		AN_DIAG_LR_TURN_LIGHT_OUT, //25 
	/*26*/		AN_DIAG_RR_TURN_LIGHT_OUT, 
	/*27*/		AN_DIAG_ACCELERATOR_PEDAL_CARPET_LAMP_OUT,	
	/*28*/		AN_DIAG_BRAKE_PEDAL_CARPET_LAMP_OUT,	
	/*29*/		AN_DIAG_LICENSE_LAMP_OUT,	
	/*30*/		AN_DIAG_HSD_RESERVED_OUT_1, //30	
	/*31*/		AN_DIAG_HIGH_BRAKE_LIGHT_OUT,	
	/*32*/		AN_DIAG_TOWBAR_BRAKE_LIGHT_OUT, 
	/*33*/		AN_DIAG_LR_FOG_OUT,	
	/*34*/		AN_DIAG_RR_FOG_OUT, 
	/*35*/		AN_DIAG_TOWBAR_REVERSE_LIGHT_OUT, //35	
	/*36*/		AN_DIAG_TURN_R_FOR_BAT,	
	/*37*/		AN_DIAG_TOWBAR_L_TURN_LIGHT_OUT,	
	/*38*/		AN_DIAG_TOWBAR_L_POS_LAMP_OUT,	
	/*39*/		AN_DIAG_TOWBAR_R_POS_LAMP_OUT,	
	/*40*/		AN_DIAG_TOWBAR_R_TURN_LIGHT_OUT,	
	/*41*/		AN_DIAG_TOWBAR_R_FOG_OUT,	
	/*42*/		AN_DIAG_H_B_RES1_PLUS_OUT,	
	/*43*/		AN_DIAG_H_B_RES1_MINUS_OUT,	
	/*44*/		AN_DIAG_RL_SEAT_CUSHION_ADJUST_OUT_DIAG_AN,	
	/*45*/		AN_DIAG_RR_SEAT_CUSHION_ADJUST_OUT_DIAG_AN, 
	/*46*/		AN_DIAG_TRUNK_LAMP_OUT,	
	/*47*/		AN_DIAG_LR_DOOR_LOCK_OUT_DIAG_AN,	
	/*48*/		AN_DIAG_L_CHILD_LOCK_LOCK_OUT_DIAG_AN,	
	/*49*/		AN_DIAG_FUEL_CAP_UNLOCK_OUT_DIAG_AN,	
	/*50*/		AN_DIAG_UP_TRUNK_L_POLES_OUT_DIAG_AN, 
	/*51*/		AN_DIAG_UP_TRUNK_LATCH_OUT_DIAG_AN,	
	/*52*/		AN_DIAG_R_CHILD_LOCK_LOCK_OUT_DIAG_AN,	
	/*53*/		AN_DIAG_CHARGING_FLAP_LOCK_OUT_DIAG_AN, 
	/*54*/		AN_DIAG_DOWN_TRUNK_OUT_DIAG_AN, 
	/*55*/		AN_DIAG_TOWBAR_OUT_DIAG_AN, 
	/*56*/		AN_DIAG_RL_HEADREST_OUT_DIAG_AN, 
	/*57*/		AN_DIAG_UP_TRUNK_R_POLES_OUT_DIAG_AN, 
	/*58*/		AN_DIAG_RL_SEAT_BACKREST_ADJUST_OUT_DIAG_AN,	
	/*59*/		AN_DIAG_RR_HEADREST_OUT_DIAG_AN, 
	/*60*/		AN_DIAG_UP_RR_SEAT_CUSHION_ADJUST_OUT_DIAG_AN, 
	/*61*/		AN_DIAG_DOWN_TRUNK_LATCH_2_OUT_DIAG_AN,	
	/*62*/		AN_DIAG_BRAKE_PEDAL_IN_OUT_DIAG_AN,	
	/*63*/		AN_DIAG_R_WIPER_LOW_SPEED_OUT_DIAG_AN,	
	/*64*/		AN_DIAG_R_DRL_OUT,	
	/*65*/		AN_DIAG_F_Park_Light_OUT,	
	/*66*/		AN_DIAG_FL_CornerLa_OUT,	
	/*67*/		AN_DIAG_FR_CornerLa_OUT,	
	/*68*/		AN_DIAG_FL_Footli_OUT,	
	/*69*/		AN_DIAG_FR_Footli_OUT,	
	/*70*/		AN_DIAG_R_HihgtBeam_OUT,	
	/*71*/		AN_DIAG_R_LowBeam_OUT,	
	/*72*/		AN_DIAG_F_FogLight_OUT, 
	/*73*/		AN_DIAG_LowBrakeLight_OUT,	
	/*74*/		AN_DIAG_R_Fog_Light_OUT,	
	/*75*/		AN_DIAG_BackupLamp_OUT, 
	/*76*/		AN_DIAG_BackLight_OUT,	
	/*77*/		AN_DIAG_L_LowBeam_OUT,
	/*78*/		AN_DIAG_12V_ENERGY_SAVE_OUT,
	/*79*/		AN_DIAG_FL_SCU_BACKREST_OUT,
	/*80*/		AN_DIAG_RL_SCU_BACKREST_OUT,
	/*81*/		AN_DIAG_HIGH_BEAM_OUT,
	/*82*/		AN_DIAG_Guard_Horm_OUT,
	/*83*/		AN_DIAG_FL_SCU_CUSHION_OUT,
	/*84*/		AN_DIAG_RL_SCU_CUSHION_OUT,
	/*85*/		AN_DIAG_SUNSHADE_MOTOR_OPEN_OUT,
	/*86*/		AN_DIAG_SUNSHADE_MOTOR_CLOSE_OUT,
	/*87*/		AN_DIAG_CHARGE_PORT_COVER_LOCK_PLUS_OUT,
	/*88*/		AN_DIAG_CHARGE_PORT_COVER_LOCK_MINS_OUT,
	/*89*/		AN_DIAG_RL_BrakeLight_OUT,
	/*90*/		AN_DIAG_FL_PARKLIGHT_OUT,
	/*91*/		AN_DIAG_RR_BrakeLight_OUT,
	/*92*/		AN_DIAG_RR_Fixup_SIDE_TURN_OUT,
	/*93*/		AN_DIAG_FTIV_OUT,
	/*94*/		AN_DIAG_Through_PARKLIGHT_OUT,
	/*95*/		AN_DIAG_FL_FOG_OUT,
	/*96*/		AN_DIAG_RL_Activity_SIDE_TURN_OUT,
	/*97*/		AN_DIAG_L_CORNER_LIGHT_OUT,
	/*98*/		AN_DIAG_LOGO_Light_OUT,
	/*99*/		AN_DIAG_RR_Activity_SIDE_TURN_OUT,
	/*100*/		AN_DIAG_RL_Fixup_SIDE_TURN_OUT,
	/*101*/		AN_DIAG_F_ADA_Mark_Light_OUT,
	/*102*/		AN_DIAG_HEADLAMP_HIGHT_ADJUST_OUT,
    /*103*/     AN_DIAG_FL_SEAT_HEIGHT_ADJUST_PLUS_OUT,
    /*104*/     AN_DIAG_FL_SEAT_HEIGHT_ADJUST_MINUS_OUT,
    /*105*/     AN_DIAG_MOVE_INSTRUMENT_PANEL_FR_ADJUST_PLUS_OUT,
    /*106*/     AN_DIAG_MOVE_INSTRUMENT_PANEL_FR_ADJUST_MINUS_OUT,
    /*107*/     AN_DIAG_Electric_Sunshade_Or_Left_Electric_Suction_OUT,
    /*108*/     AN_DIAG_Electric_Sunshade_Or_Left_Electric_Suction_Close_OUT,
    /*109*/     AN_DIAG_RL_DOOR_LOCK_MOTOR_PLUS_OUT,
    /*110*/     AN_DIAG_RL_CHILD_LOCK_PLUS_OUT,
    /*111*/     AN_DIAG_RL_ELECTRIC_RELEASE_LOCK_COM_OUT,
    /*112*/     AN_DIAG_FL_DOOR_LOCK_MOTOR_PLUS_OUT,
    /*113*/     AN_DIAG_FL_ELECTRIC_LOCK_COM_OUT,
    /*114*/     AN_DIAG_F_ADA_Mark_Light_OUT_OUT,

    NUM_OF_AN_DIAGS, //end
} AN_DIAG_ENUM;

typedef enum
{
    DG_MUX_4, //Slave1:4
    DG_MUX_5, 
    DG_MUX_6, 
    DG_MUX_7,
    DG_MUX_SLAVE_COUNT,//
    NUM_OF_DN_MUX  = DG_MUX_SLAVE_COUNT   //end
} DN_MUX_ENUM;

typedef enum
{
    AN_MUX_1,
    AN_MUX_2,
    AN_MUX_3,
    AN_MUX_4,
    AN_MUX_5,
//    AN_MUX_6,
    AN_MUX_7,
    AN_MUX_8,
    AN_MUX_9,
//    AN_MUX_10,
//    AN_MUX_11,
    AN_MUX_12,
    AN_MUX_13,
    AN_MUX_14,
	AN_MUX_SLAVE_COUNT,
	NUM_OF_AN_MUX = AN_MUX_SLAVE_COUNT //end

} AN_MUX_ENUM;

#define NUM_OF_MUX      (NUM_OF_DN_MUX+NUM_OF_AN_MUX)

#define AIN_MCU_HSD_1_DIAG_AN             AN_MUX_13,MUX_CH3
#define AIN_MCU_HSD_3_DIAG_AN             AN_MUX_13,MUX_CH0
#define AIN_MCU_HSD_4_DIAG_AN             AN_MUX_13,MUX_CH7
#define AIN_MCU_HSD_5_DIAG_AN             AN_MUX_13,MUX_CH5

#define AIN_MCU_8243_1_DIAG_AN             AN_MUX_13,MUX_CH2
#define AIN_MCU_8243_2_DIAG_AN             AN_MUX_18,MUX_CH2



#define  DIG_HALL_IN_RL_SEAT_CUSHION_HALL_IN_P       (PORT_6,3)     
#define  DIG_HALL_IN_R_PLG_B_HALL_IN                 (PORT_10,14)   
#define  DIG_HALL_IN_R_PLG_A_HALL_IN                 (PORT_17,1)    
#define  DIG_HALL_IN_RR_SEAT_CUSHION_HALL_IN_N       (PORT_6,0)     
#define  DIG_HALL_IN_RR_SEAT_CUSHION_HALL_IN_P       (PORT_3,6)     
#define  DIG_HALL_IN_DOWN_TRUNK_B_HALL_IN            (PORT_17,4)    
#define  DIG_HALL_IN_DOWN_TRUNK_A_HALL_IN            (PORT_17,3)    
#define  DIG_HALL_IN_ACCELERATOR_PEDAL_POS_HALL_IN_N (PORT_5,4)     
#define  DIG_HALL_IN_BRAKE_PEDAL_POS_HALL_IN_N       (PORT_3,7)     
#define  DIG_HALL_IN_RL_SEAT_BACKREST_HALL_IN_N      (PORT_6,14)    
#define  DIG_HALL_IN_L_PLG_A_HALL_IN                 (PORT_10,12)   
#define  DIG_HALL_IN_L_PLG_B_HALL_IN                 (PORT_10,13)   
#define  DIG_HALL_IN_RR_SEAT_BACKREST_HALL_IN_P      (PORT_6,2)     
#define  DIG_HALL_IN_RR_SEAT_BACKREST_HALL_IN_N      (PORT_6,4)     
#define  DIG_HALL_IN_BRAKE_PEDAL_HALL_IN             (PORT_17,2)    
#define  DIG_HALL_IN_ACCELERATOR_PEDAL_HALL_IN       (PORT_17,5)    
#define  DIG_HALL_IN_BRAKE_PEDAL_POS_HALL_IN_P       (PORT_5,6)     
#define  DIG_HALL_IN_ACCELERATOR_PEDAL_POS_HALL_IN_P (PORT_5,3)     
#define  DIG_HALL_IN_TOWBAR_HALL_IN                  (PORT_10,7)    
#define  DIG_HALL_IN_RR_WIN_HALL_IN_P                (PORT_10,8)    
#define  DIG_HALL_IN_LR_WIN_HALL_IN_N                (PORT_10,11)   
#define  DIG_HALL_IN_RR_WIN_HALL_IN_N                (PORT_10,9)    
#define  DIG_HALL_IN_LR_WIN_HALL_IN_P                (PORT_10,10)   
#define  DIG_HALL_IN_RL_SEAT_BACKREST_HALL_IN_P      (PORT_6,15)    
#define  DIG_HALL_IN_RL_SEAT_CUSHION_HALL_IN_N       (PORT_6,9)     






// #define AIN_MUX_L_TurnLa             AN_MUX_2,MUX_CH1
// #define AIN_MUX_HIGH_BEAM            AN_MUX_19,MUX_CH7
// #define AIN_MUX_F_Wiper              AN_MUX_10,MUX_CH4
// #define AIN_MUX_WiperInterval        AN_MUX_15,MUX_CH6
// #define AIN_MUX_St_wheel_U_D         AN_MUX_2,MUX_CH0
// #define AIN_MUX_St_wheel_L_R         AN_MUX_15,MUX_CH7
// #define AIN_MUX_Resistance_Collect   AN_MUX_2,MUX_CH3
// #define AIN_MUX_SSB_SW1              AN_MUX_8,MUX_CH0
// #define AIN_MUX_SSB_SW2              AN_MUX_18,MUX_CH0
// #define AIN_MUX_Brake1_IN            AN_MUX_16,MUX_CH2
// #define AIN_MUX_Brake2_IN            AN_MUX_10,MUX_CH5
// #define AIN_MUX_FL_SeatT             AN_MUX_3,MUX_CH2
// #define AIN_MUX_FL_BrTsensor         AN_MUX_3,MUX_CH1
// #define AIN_MUX_FR_SeatT_sensor      AN_MUX_13,MUX_CH5
// #define AIN_MUX_FR_BrTsensor         AN_MUX_9,MUX_CH4
// #define AIN_MUX_Evaporator_Tsensor   AN_MUX_5,MUX_CH7
// #define AIN_MUX_InDr_Tsensor         AN_MUX_19,MUX_CH2
// #define AIN_MUX_OUT_Tsensor          AN_MUX_14,MUX_CH5
// #define AIN_MUX_FR_Tsensor           AN_MUX_18,MUX_CH7
// #define AIN_MUX_FR_FootTsensor       AN_MUX_5,MUX_CH1
// #define AIN_MUX_FL_FaceTsensor       AN_MUX_18,MUX_CH5
// #define AIN_MUX_FL_FootTsensor       AN_MUX_5,MUX_CH2
// #define AIN_MUX_RefrigerateP_FB      AN_MUX_3,MUX_CH3
// #define AIN_MUX_HPT_Tsensor          AN_MUX_3,MUX_CH0
// #define AIN_MUX_HPT_Psensor          AN_MUX_7,MUX_CH5
// #define AIN_MUX_LPT_Tsensor          AN_MUX_14,MUX_CH4
// #define AIN_MUX_LPT_Psensor          AN_MUX_13,MUX_CH3
// #define AIN_MUX_PT_Tsensor1          AN_MUX_13,MUX_CH0
// #define AIN_MUX_PT_psensor1          AN_MUX_14,MUX_CH7
// #define AIN_MUX_PT_Tsensor2          AN_MUX_14,MUX_CH3
// #define AIN_MUX_PT_Psensor2          AN_MUX_14,MUX_CH6
// #define AIN_MUX_ChT_NTC              AN_MUX_13,MUX_CH2
// #define AIN_MUX_Tsensor_NTC          AN_MUX_13,MUX_CH1
// #define AIN_MUX_BlowerSp_FB          AN_MUX_18,MUX_CH2
// #define AIN_MUX_L_Anti_pinch         AN_MUX_11,MUX_CH6
// #define AIN_MUX_R_Anti_pinch         AN_MUX_11,MUX_CH5

// #define AIN_MUX_VCC_D_AN             AN_MUX_14,MUX_CH0
// #define AIN_MUX_VCC_LH_AN            AN_MUX_5,MUX_CH0
// #define AIN_MUX_HSD_6_DIAG_AN        AN_MUX_16,MUX_CH5
// #define AIN_MUX_L_Motor_DIAG_AN      AN_MUX_17,MUX_CH6
// #define AIN_MUX_FL_Lumbar_DIAG_AN    AN_MUX_8,MUX_CH7
// #define AIN_MUX_FL_Lumbar1_DIAG_AN   AN_MUX_8,MUX_CH5
// #define AIN_MUX_HSD_IS_1             AN_MUX_16,MUX_CH3
// #define AIN_MUX_HSD_IS_2             AN_MUX_8,MUX_CH3
// #define AIN_MUX_HSD_IS_8             AN_MUX_10,MUX_CH3
// #define AIN_MUX_El_LockUnlock_DIAG_AN AN_MUX_8,MUX_CH6
// #define AIN_MUX_Washing_DIAG_AN      AN_MUX_17,MUX_CH4
// #define AIN_MUX_HSD_IS_4             AN_MUX_17,MUX_CH1
// #define AIN_MUX_HSD_2_DIAG_AN        AN_MUX_12,MUX_CH4
// #define AIN_MUX_R_Motor_DIAG_AN      AN_MUX_8,MUX_CH4
// #define AIN_MUX_HSD_IS_6             AN_MUX_17,MUX_CH3
// #define AIN_MUX_HSD_5_DIAG_AN        AN_MUX_16,MUX_CH0
// #define AIN_MUX_Louver_DIAG_AN       AN_MUX_16,MUX_CH7
// #define AIN_MUX_Havelock_DIAG_AN     AN_MUX_16,MUX_CH6
// #define AIN_MUX_HSD_IS_7             AN_MUX_20,MUX_CH6
// #define AIN_MUX_HSD_IS_3             AN_MUX_20,MUX_CH3
// #define AIN_MUX_RR_Dome_LED_DIAG     AN_MUX_12,MUX_CH2
// #define AIN_MUX_RL_Dome_LED_DIAG     AN_MUX_12,MUX_CH3
// #define AIN_MUX_FR_Dome_LED_DIAG     AN_MUX_12,MUX_CH1
// #define AIN_MUX_FL_Dome_LED_DIAG     AN_MUX_12,MUX_CH0
// #define AIN_MUX_LSD_RES5_DIAG        AN_MUX_20,MUX_CH5
// #define AIN_MUX_AC1_DIAG_AN          AN_MUX_6,MUX_CH5
// #define AIN_MUX_AC4_DIAG_AN          AN_MUX_6,MUX_CH7
// #define AIN_MUX_AC3_DIAG_AN          AN_MUX_6,MUX_CH6
// #define AIN_MUX_BlowerSp_CTL_AN      AN_MUX_18,MUX_CH1
// #define AIN_MUX_AC2_DIAG_AN          AN_MUX_6,MUX_CH4
// #define AIN_MUX_SSB_Amber3_AN        AN_MUX_8,MUX_CH2
// #define AIN_MUX_HSD_7_DIAG_AN        AN_MUX_5,MUX_CH4
// #define AIN_MUX_HSD_1_DIAG_AN        AN_MUX_5,MUX_CH6
// #define AIN_MUX_HSD_3_DIAG_AN        AN_MUX_12,MUX_CH5
// #define AIN_MUX_HSD_4_DIAG_AN        AN_MUX_10,MUX_CH0
// #define AIN_MUX_HSD_8_DIAG_AN        AN_MUX_20,MUX_CH7
// #define AIN_MUX_Brake1_IN_AN         AN_MUX_16,MUX_CH2
// #define AIN_MUX_Brake2_IN_AN         AN_MUX_10,MUX_CH5

/* Inputs Enum */

                                





typedef enum
{
    /********* MCU ************/
    SI_DOWN_TRUNK_RESET_1_IN,       //[0]P10.0,J4-5             TRUE  
    SI_DOWN_TRUNK_PAWL_1_IN,        //[1]P20.9 J4-27            TRUE
    SI_UP_TRUNK_LATCH_IN,           //[2]P22.0 J4-2             TRUE
    SI_UP_TRUNK_PAWL_IN,            //[3]P20.8 J4-26            TRUE
	SI_UP_TRUNK_RESET_IN,           //[4]P10.5 J4-28            TRUE
    SI_DOWN_TRUNK_OPEN_2_R_IN,      //[5]P20.10 J4-1            TRUE
    SI_DOWN_TRUNK_RESET_2_IN,       //[6]P10.6 J4-31            TRUE
    SI_DOWN_TRUNK_PAWL_2_IN,        //[7]P17.0 J4-6             TRUE
    SI_DOWN_TRUNK_OPEN_1_L_IN,      //[8]P10.1 J4-4             TRUE
    SI_IGN_FB_IN,                   //[9]AP4.4 J4-53            TRUE 
    SI_R_WIPER_PARK_IN,             //[10]P22.2 J4-37           TRUE 

    
    /********* Slave ************/
	
	SI_DI_RES_1_IN,                 //[11]    MUX_2:X0 J4-36,   ERR    选贴未贴二极管
	SI_DI_RES_3_IN,                 //[12]    MUX_3:X0 J4-9            
	SI_DI_RES_2_IN,                 //[13]    MUX_3:X1 J4-10    
	SI_DI_RES_4_IN,                 //[14]    MUX_3:X2 J4-35    ERR    选贴未贴二极管
	SI_Slave_DOWN_TRUNK_PAWL_1_IN,	//[15]    MUX_7:X0 J4-27    
	SI_Slave_UP_TRUNK_PAWL_IN,		//[16]    MUX_7:X1 J4-26    
	SI_Slave_UP_TRUNK_LATCH_IN,		//[17]    MUX_7:X2 J4-2     
	SI_Slave_DOWN_TRUNK_OPEN_2_R_IN,//[18]    MUX_7:X3 J4-1     

//-----------------------------------------------------------------
    
	SI_R_SEAT_FOLD_SW_IN,			//[19]    MUX_7:X4 J4-56    
	SI_LR_TURN_LIGHT_FB_IN,		    //[20]    MUX_7:X5 J4-55    
	SI_CHARGING_FLAP_HOOD_LOCK_IN,  //[21]    MUX_7:X7 J4-54    
	SI_HOOD_LOCK_ON_IN,		        //[22]    MUX_8:X0 J4-32    
	SI_RR_TURN_LIGHT_FB_IN,	        //[23]    MUX_8:X2 J4-57    
	SI_HOOD_LOCK_NC_IN,		        //[24]    MUX_8:X3 J4-58    
	SI_R_CHILD_LOCK_STA_FB_IN,      //[25]    MUX_8:X5 J4-61    
	SI_CHARGING_FLAP_FB_IN,	        //[26]    MUX_8:X6 J4-33   
//-----------------------------------------------------------------


    
	SI_L_CHILD_LOCK_STA_FB_IN,      //[27]    MUX_8:X7 J4-34    
	SI_LR_DOOR_FB_IN,			    //[28]    PTE_10 J4-8       
	SI_Slave_DOWN_TRUNK_RESET_2_IN, //[29]    PTB_5 J4-31      
	SI_Slave_DOWN_TRUNK_RESET_1_IN, //[30]    PTB_4 J4-5        
	SI_Slave_DOWN_TRUNK_OPEN_1_L_IN,//[31]    PTD_7 J4-4        
	SI_Slave_UP_TRUNK_RESET_IN,		//[32]    PTD_6 J4-28       
	SI_Slave_IGN_FB_IN,				//[33]    PTD_5 J4-53      
	SI_Slave_DOWN_TRUNK_PAWL_2_IN,  //[34]    PTB_13 J4-6       
//-----------------------------------------------------------------


	SI_RR_DOOR_FB_IN,		        //[35]    PTC_7 J4-7        
	SI_DOWN_TRUNK_IN_SW_IN,         //[36]    PTA_13 J4-30      
	SI_UP_TRUNK_OUT_SW_IN,          //[37]    PTA_12 J4-29      
	SI_UP_TRUNK_IN_SW_IN,	        //[38]    PTA_10 J4-3      



    /********* Analog ************/

    SI_FUEL_CAP_STA_ON_5V_IN,       //J4-46
    SI_FUEL_CAP_STA_OFF_5V_IN,      //J4-50

    SI_LR_WIN_SW_MANUAL_UP_IN,      //J4-18
    SI_LR_WIN_SW_MANUAL_DOWN_IN,   
    SI_LR_WIN_SW_AUTOUP_IN,     
    SI_LR_WIN_SW_AUTODOWN_IN,   

    SI_RR_WIN_SW_MANUAL_UP_IN,      //J4-17
    SI_RR_WIN_SW_MANUAL_DOWN_IN,   
    SI_RR_WIN_SW_AUTOUP_IN,     
    SI_RR_WIN_SW_AUTODOWN_IN,   

    SI_RL_SEAT_BACKREST_ADJUST_SW_BACKWORD_IN, //J4-49
    SI_RL_SEAT_BACKREST_ADJUST_SW_FORWARD_IN,  

    SI_RR_SEAT_BACKREST_ADJUST_SW_BACKWORD_IN, //J4-47
    SI_RR_SEAT_BACKREST_ADJUST_SW_FORWARD_IN,  

    SI_RL_SEAT_CUSHION_ADJUST_SW_BACKWORD_IN,//J4-40
    SI_RL_SEAT_CUSHION_ADJUST_SW_FORWARD_IN,
 
    SI_RR_SEAT_CUSHION_ADJUST_SW_BACKWORD_IN,//J4-41
    SI_RR_SEAT_CUSHION_ADJUST_SW_FORWARD_IN,

    SI_THIRD_L_SEAT_BELT_SW_IN,     //J4-16

    SI_THIRD_R_SEAT_BELT_SW_IN,     //J4-12

    SI_THIRD_R_SEAT_SW_OCCUPIED_IN,     //J4-15

    SI_THIRD_L_SEAT_SW_OCCUPIED_IN,     //J4-14

    SI_SUSPENSION_UP_IN,       //J4-22
    SI_SUSPENSION_DOWN_IN,

    
    /********* Analog ************/   
	
	SI_LF_WIN_SW_MANUAL_UP_IN,      
    SI_LF_WIN_SW_MANUAL_DOWN_IN,   
    SI_LF_WIN_SW_AUTOUP_IN,     
    SI_LF_WIN_SW_AUTODOWN_IN,   

    SI_RF_WIN_SW_MANUAL_UP_IN,      
    SI_RF_WIN_SW_MANUAL_DOWN_IN,   
    SI_RF_WIN_SW_AUTOUP_IN,     
    SI_RF_WIN_SW_AUTODOWN_IN,   
	
	SI_TEST_1_IN,
	SI_TEST_2_IN,
	SI_TEST_3_IN,
	SI_TEST_4_IN,
	SI_TEST_5_IN,
	SI_TEST_6_IN,
	SI_TEST_7_IN,
	SI_TEST_8_IN,
	SI_TEST_9_IN,
	SI_TEST_10_IN,
	
	SI_TEST_11_IN,
	SI_TEST_12_IN,
	SI_TEST_13_IN,
	SI_TEST_14_IN,
	SI_TEST_15_IN,
	SI_TEST_16_IN,
	SI_TEST_17_IN,
	SI_TEST_18_IN,
	SI_TEST_19_IN,
	SI_TEST_20_IN,
	
	SI_TEST_21_IN,
	SI_TEST_22_IN,
	SI_TEST_23_IN,
	SI_TEST_24_IN,
	SI_TEST_25_IN,
	SI_TEST_26_IN,
	SI_TEST_27_IN,
	SI_TEST_28_IN,
	SI_TEST_29_IN,
	SI_TEST_30_IN,
	
	SI_TEST_31_IN,
	SI_TEST_32_IN,
	SI_TEST_33_IN,
	SI_TEST_34_IN,
	SI_TEST_35_IN,
	SI_TEST_36_IN,
	SI_TEST_37_IN,
	SI_TEST_38_IN,
	SI_TEST_39_IN,
	SI_TEST_40_IN,
	
	SI_TEST_41_IN,
	SI_TEST_42_IN,
	SI_TEST_43_IN,
	SI_TEST_44_IN,
	SI_TEST_45_IN,
	SI_TEST_46_IN,
	SI_TEST_47_IN,
	SI_TEST_48_IN,
	SI_TEST_49_IN,
	SI_TEST_50_IN,
	
	SI_TEST_51_IN,
	SI_TEST_52_IN,
	SI_TEST_53_IN,
	SI_TEST_54_IN,
	SI_TEST_55_IN,
	SI_TEST_56_IN,
	SI_TEST_57_IN,
	SI_TEST_58_IN,
	SI_TEST_59_IN,
	SI_TEST_60_IN,
	
	SI_TEST_61_IN,
	SI_TEST_62_IN,
	SI_TEST_63_IN,
	SI_TEST_64_IN,
	SI_TEST_65_IN,
	SI_TEST_66_IN,
	SI_TEST_67_IN,
	SI_TEST_68_IN,
	SI_TEST_69_IN,
	SI_TEST_70_IN,
	
	SI_TEST_71_IN,
	SI_TEST_72_IN,
	SI_TEST_73_IN,
	SI_TEST_74_IN,
	SI_TEST_75_IN,
	SI_TEST_76_IN,
	SI_TEST_77_IN,
	SI_TEST_78_IN,
	SI_TEST_79_IN,
	SI_TEST_80_IN,


    NUM_OF_INPUTS,                  // end
    /*********************************/

} INPUTS_ENUM;
    
typedef enum
{
  HALL_IN_RL_SEAT_CUSHION_HALL_IN_P,        //J5-1  /*P6.3*/
  HALL_IN_R_PLG_B_HALL_IN,                  //J5-2  /*P10.14*/
  HALL_IN_R_PLG_A_HALL_IN,                  //J5-3  /*P17.1*/
  HALL_IN_RR_SEAT_CUSHION_HALL_IN_N,        //J5-4  /*P6.0*/
  HALL_IN_RR_SEAT_CUSHION_HALL_IN_P,        //J5-5  /*P3.6*/
  HALL_IN_DOWN_TRUNK_B_HALL_IN,             //J5-6  /*P17.4*/
  HALL_IN_DOWN_TRUNK_A_HALL_IN,             //J5-7  /*P17.3*/
  HALL_IN_ACCELERATOR_PEDAL_POS_HALL_IN_N,  //J5-8  /*P5.4*/
  HALL_IN_BRAKE_PEDAL_POS_HALL_IN_N,        //J5-9  /*P3.7*/
  HALL_IN_RES_HALL_IN,                      //J5-10 /*P5.2*/
  HALL_IN_RL_SEAT_BACKREST_HALL_IN_N,       //J5-11 /*P6.14*/
  HALL_IN_L_PLG_A_HALL_IN,                  //J5-12 /*P10.12*/
  HALL_IN_L_PLG_B_HALL_IN,                  //J5-13 /*P10.13*/
  HALL_IN_RR_SEAT_BACKREST_HALL_IN_P,       //J5-14 /*P6.2*/
  HALL_IN_RR_SEAT_BACKREST_HALL_IN_N,       //J5-15 /*P6.4*/
  HALL_IN_BRAKE_PEDAL_HALL_IN,              //J5-16 /*P17.2*/
  HALL_IN_ACCELERATOR_PEDAL_HALL_IN,        //J5-17 /*P17.5*/
  HALL_IN_BRAKE_PEDAL_POS_HALL_IN_P,        //J5-18 /*P5.6*/
  HALL_IN_ACCELERATOR_PEDAL_POS_HALL_IN_P,  //J5-19 /*P5.3*/
  HALL_IN_TOWBAR_HALL_IN,                   //J5-20   /*P10.7*/
  HALL_IN_RR_WIN_HALL_IN_P,                 //J5-21 /*P10.8*/
  HALL_IN_LR_WIN_HALL_IN_N,                 //J5-22 /*P10.11*/
  HALL_IN_RR_WIN_HALL_IN_N,                 //J5-23 /*P10.9*/
  HALL_IN_LR_WIN_HALL_IN_P,                 //J5-24 /*P10.10*/
  HALL_IN_RL_SEAT_BACKREST_HALL_IN_P,       //J5-26 /*P6.15*/
  HALL_IN_RL_SEAT_CUSHION_HALL_IN_N,        //J5-27 /*P6.9*/
  NUM_OF_HALL_IN,                           //end

}HALL_IN_ENUM;

extern const DIN_CONFIG_STRUCT c_s_DIN_CONFIG[];

extern const UINT8 c_u8_Num_Of_DIN_CONFIG;

extern const AIN_CONFIG_STRUCT c_s_AIN_CONFIG[];

extern const UINT8 c_u8_Num_Of_AIN_CONFIG;

extern const MUX_CTRL_STRUCT c_s_MUX_CONTROL;

extern const UINT8 c_longDebounceTime[NUM_OF_INPUTS];

typedef struct
{
    UINT8 low_vbat_th;
    UINT8 high_vbat_th;
} InputReadVoltageCfg_S;

extern const InputReadVoltageCfg_S c_inputReadVoltageCfg[NUM_OF_INPUTS];

extern const UINT8 c_u8_lowV_TH;
extern const UINT8 c_u8_lowVRecover_TH;
extern const UINT8 c_u8_HighV_TH;
extern const UINT8 c_u8_HighVRecover_TH;
extern const UINT16 c_u16_wiper_interval[];

/*****************************************************************************/
#endif
/*************************end of hwa_inputs_cfg.h********************************/

/******************************************************************************
Revision Notes:

For each change to this file, be sure to record:
1. Who made the change and when the change was made.
2. Why the change was made and the intended result.

Date     By     Reason For Change
mm/dd/yy  XXX     -----------------


******************************************************************************/
