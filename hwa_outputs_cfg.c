/******************************************************************************
COPYRIGHT 2012   : ATECH
Project          :
Source File Name : hwa_outputs_Cfg.c
Group            : SoftWare Team
Author           :
Date First Issued: 11/20/2012
********************************Documentation**********************************
Purpose -  This file is
********************************RevisionHistory********************************
_______________________________________________________________________________
Date : MM/DD/YY    Release        Changes Description                  Author
Date : 11/20/2012    1.0

******************************************************************************/

#define hwa_inputs_cfg_c

/* #include */
// #include "sys_micro.h"
// #include "system.h"

#include "hwa_outputs_cfg.h"
#include "drv_pal.h"
#include "Pwm.h"
#include "hwa_sa521xxhhp.h"
#include "hwa_tmm8512.h"
#include "hwa_tmm872x.h"
#include "hwa_sa5290x.h"
#include "hwa_HSD_Nxp.h"
#include "hwa_YTM32.h"


/* #define */
#define L (0x00)
#define H (0x01)

/* typedef */
/* static variables */
/* static constants */

/*********** OUTPUT_CONFIG_STRUCT *******************/
const DOUT_CONFIG_STRUCT c_s_DOUT_CONFIG[NUM_OF_OUTPUTS] =
{
    //CS_HB_1, SA52122x
    {SO_CHARGE_LED_R_OUT,         SA521xxhhp_PWM_OUT, SA52106HHP_PWM1, SA52106HHP_SEL_1, SA52106HHP_HB1, H},
	{SO_CHARGE_LED_G_OUT,		  SA521xxhhp_PWM_OUT, SA52106HHP_PWM2, SA52106HHP_SEL_1, SA52106HHP_HB2, H},
	{SO_CHARGE_LED_B_OUT,		  SA521xxhhp_PWM_OUT, SA52106HHP_PWM3, SA52106HHP_SEL_1, SA52106HHP_HB3, H},
	{SO_HALL_PWR_OUT,		      SA521xxhhp_OUT, 0, SA52106HHP_SEL_1, SA52106HHP_HB4, H},
	{SO_L_Smart_Driving_Little_Blue_LIGHT_OUT,		      SA521xxhhp_OUT, 0, SA52106HHP_SEL_1, SA52106HHP_HB5, H},
	{SO_R_Smart_Driving_Little_Blue_LIGHT_OUT,		      SA521xxhhp_OUT, 0, SA52106HHP_SEL_1, SA52106HHP_HB6, H},
	{SO_HB_RES_3_OUT,		      SA521xxhhp_OUT, 0, SA52106HHP_SEL_1, SA52106HHP_HB7, H},
	{SO_HB_RES_6_OUT,		      SA521xxhhp_OUT, 0, SA52106HHP_SEL_1, SA52106HHP_HB8, H},
	{SO_HB_RES_8_OUT,		      SA521xxhhp_OUT, 0, SA52106HHP_SEL_1, SA52106HHP_HB9, H},
	{SO_HB_RES_4_OUT,		      SA521xxhhp_OUT, 0, SA52106HHP_SEL_1, SA52106HHP_HB10, H},
	{SO_HB_RES_5_OUT,		      SA521xxhhp_OUT, 0, SA52106HHP_SEL_1, SA52106HHP_HB11, H},
	{SO_HB_RES_7_OUT,		      SA521xxhhp_OUT, 0, SA52106HHP_SEL_1, SA52106HHP_HB12, H},

	//CS_HB_2, TMM8512
    {SO_HB_RES_9_OUT,             TMM8512_OUT, 0, TMM8512_SEL_1, TMM8512_HB1, H},
    {SO_HB_RES_10_OUT,            TMM8512_OUT, 0, TMM8512_SEL_1, TMM8512_HB2, H},
    {SO_HB_RES_11_OUT,            TMM8512_OUT, 0, TMM8512_SEL_1, TMM8512_HB3, H},
    {SO_HB_RES_12_OUT,            TMM8512_OUT, 0, TMM8512_SEL_1, TMM8512_HB4, H},
    {SO_HB_RES_13_OUT,            TMM8512_OUT, 0, TMM8512_SEL_1, TMM8512_HB5, H},
    {SO_HB_RES_14_OUT,            TMM8512_OUT, 0, TMM8512_SEL_1, TMM8512_HB6, H},
    {SO_HB_RES_15_OUT,            TMM8512_OUT, 0, TMM8512_SEL_1, TMM8512_HB7, H},
    {SO_HB_RES_16_OUT,            TMM8512_OUT, 0, TMM8512_SEL_1, TMM8512_HB8, H},
    {SO_HB_RES_17_OUT,            TMM8512_OUT, 0, TMM8512_SEL_1, TMM8512_HB9, H},
    {SO_HB_RES_19_OUT,            TMM8512_OUT, 0, TMM8512_SEL_1, TMM8512_HB10, H},
    {SO_HB_RES_18_OUT,            TMM8512_OUT, 0, TMM8512_SEL_1, TMM8512_HB11, H},
    {SO_HB_RES_20_OUT,            TMM8512_OUT, 0, TMM8512_SEL_1, TMM8512_HB12, H},

	//CS_92108_1, SA52918x
	{SO_LR_WIN_UP_OUT,			      SA5290x_OUT, 0, SA5290x_SEL_1, SA5290x_CHANNEL1, H},
	{SO_LR_WIN_DOWN_OUT,	          SA5290x_OUT, 0, SA5290x_SEL_1, SA5290x_CHANNEL2, H},
	{SO_LR_DOOR_LOCK_OUT,	          SA5290x_OUT, 0, SA5290x_SEL_1, SA5290x_CHANNEL3, H},
	{SO_LR_DOOR_UNLOCK_OUT,			  SA5290x_OUT, 0, SA5290x_SEL_1, SA5290x_CHANNEL4, H},
	{SO_CHARGING_FLAP_UNLOCK_OUT,	  SA5290x_OUT, 0, SA5290x_SEL_1, SA5290x_CHANNEL5, H},
	{SO_CHARGING_FLAP_LOCK_OUT,	      SA5290x_OUT, 0, SA5290x_SEL_1, SA5290x_CHANNEL6, H},
	{SO_RR_DOOR_UNLOCK_OUT,			  SA5290x_OUT, 0, SA5290x_SEL_1, SA5290x_CHANNEL7, H},
    {SO_RR_DOOR_LOCK_OUT,		      SA5290x_OUT, 0, SA5290x_SEL_1, SA5290x_CHANNEL8, H},

	//CS_92108_2, TMI872x
	{SO_RR_WIN_UP_OUT,		          TMM872x_OUT, 0, TMM872x_SEL_1, TMM872x_CHANNEL1, H},
	{SO_RR_WIN_DOWN_OUT,			  TMM872x_OUT, 0, TMM872x_SEL_1, TMM872x_CHANNEL2, H},
	{SO_FUEL_CAP_LOCK_OUT,			  TMM872x_OUT, 0, TMM872x_SEL_1, TMM872x_CHANNEL3, H},
	{SO_FUEL_CAP_UNLOCK_OUT,		  TMM872x_OUT, 0, TMM872x_SEL_1, TMM872x_CHANNEL4, H},
	{SO_DOWN_TRUNK_RESET_2_OUT,		  TMM872x_OUT, 0, TMM872x_SEL_1, TMM872x_CHANNEL5, H},
	{SO_DOWN_TRUNK_LATCH_2_OUT,		  TMM872x_OUT, 0, TMM872x_SEL_1, TMM872x_CHANNEL6, H},
	{SO_R_WIPER_LOW_SPEED_OUT,		  TMM872x_OUT, 0, TMM872x_SEL_1, TMM872x_CHANNEL7, H},
	{SO_HSD_RES1_OUT,			      TMM872x_OUT, 0, TMM872x_SEL_1, TMM872x_CHANNEL8, H},

	//CS_92108_3, TMI872x
	{SO_ACCELERATOR_PEDAL_IN_OUT,	  TMM872x_OUT, 0, TMM872x_SEL_2, TMM872x_CHANNEL1, H},
	{SO_ACCELERATOR_PEDAL_OUT_OUT,	  TMM872x_OUT, 0, TMM872x_SEL_2, TMM872x_CHANNEL2, H},
	{SO_UP_TRUNK_LATCH_OUT,	          TMM872x_OUT, 0, TMM872x_SEL_2, TMM872x_CHANNEL3, H},
	{SO_UP_TRUNK_RESET_OUT,	          TMM872x_OUT, 0, TMM872x_SEL_2, TMM872x_CHANNEL4, H},
	{SO_DOWN_TRUNK_N_OUT,			  TMM872x_OUT, 0, TMM872x_SEL_2, TMM872x_CHANNEL5, H},
	{SO_DOWN_TRUNK_P_OUT,			  TMM872x_OUT, 0, TMM872x_SEL_2, TMM872x_CHANNEL6, H},
	{SO_TOWBAR_P_OUT,			      TMM872x_OUT, 0, TMM872x_SEL_2, TMM872x_CHANNEL7, H},
	{SO_TOWBAR_N_OUT,			      TMM872x_OUT, 0, TMM872x_SEL_2, TMM872x_CHANNEL8, H},

	//CS_92108_4, SA52918x
	{SO_UP_TRUNK_L_POLES_P_OUT,			  SA5290x_OUT, 0, SA5290x_SEL_2, SA5290x_CHANNEL1, H},
	{SO_UP_TRUNK_L_POLES_N_OUT,	          SA5290x_OUT, 0, SA5290x_SEL_2, SA5290x_CHANNEL2, H},
	{SO_RL_HEADREST_P_OUT,	              SA5290x_OUT, 0, SA5290x_SEL_2, SA5290x_CHANNEL3, H},
	{SO_RL_HEADREST_N_OUT,			      SA5290x_OUT, 0, SA5290x_SEL_2, SA5290x_CHANNEL4, H},
	{SO_RR_SEAT_BACKREST_ADJUST_F_OUT,	  SA5290x_OUT, 0, SA5290x_SEL_2, SA5290x_CHANNEL5, H},
	{SO_RR_SEAT_BACKREST_ADJUST_B_OUT,	  SA5290x_OUT, 0, SA5290x_SEL_2, SA5290x_CHANNEL6, H},
	{SO_RL_SEAT_CUSHION_ADJUST_F_OUT,	  SA5290x_OUT, 0, SA5290x_SEL_2, SA5290x_CHANNEL7, H},
    {SO_RL_SEAT_CUSHION_ADJUST_B_OUT,     SA5290x_OUT, 0, SA5290x_SEL_2, SA5290x_CHANNEL8, H},

	//CS_92108_5, SA52918x
	{SO_UP_TRUNK_R_POLES_N_OUT,			  SA5290x_OUT, 0, SA5290x_SEL_3, SA5290x_CHANNEL1, H},
	{SO_UP_TRUNK_R_POLES_P_OUT,	          SA5290x_OUT, 0, SA5290x_SEL_3, SA5290x_CHANNEL2, H},
	{SO_RR_HEADREST_P_OUT,	              SA5290x_OUT, 0, SA5290x_SEL_3, SA5290x_CHANNEL3, H},
	{SO_RR_HEADREST_N_OUT,			      SA5290x_OUT, 0, SA5290x_SEL_3, SA5290x_CHANNEL4, H},
	{SO_RL_SEAT_BACKREST_ADJUST_F_OUT,	  SA5290x_OUT, 0, SA5290x_SEL_3, SA5290x_CHANNEL5, H},
	{SO_RL_SEAT_BACKREST_ADJUST_B_OUT,	  SA5290x_OUT, 0, SA5290x_SEL_3, SA5290x_CHANNEL6, H},
	{SO_RR_SEAT_CUSHION_ADJUST_F_OUT,	  SA5290x_OUT, 0, SA5290x_SEL_3, SA5290x_CHANNEL7, H},
    {SO_RR_SEAT_CUSHION_ADJUST_B_OUT,     SA5290x_OUT, 0, SA5290x_SEL_3, SA5290x_CHANNEL8, H},

	//CS_92108_6, SA52918x
	{SO_BRAKE_PEDAL_IN_OUT,			      SA5290x_OUT, 0, SA5290x_SEL_4, SA5290x_CHANNEL1, H},
	{SO_BRAKE_PEDAL_OUT_OUT,	          SA5290x_OUT, 0, SA5290x_SEL_4, SA5290x_CHANNEL2, H},
	{SO_R_CHILD_LOCK_UNLOCK_OUT,	      SA5290x_OUT, 0, SA5290x_SEL_4, SA5290x_CHANNEL3, H},
	{SO_R_CHILD_LOCK_LOCK_OUT,			  SA5290x_OUT, 0, SA5290x_SEL_4, SA5290x_CHANNEL4, H},
	{SO_DOWN_TRUNK_RESET_2_R_OUT,	      SA5290x_OUT, 0, SA5290x_SEL_4, SA5290x_CHANNEL5, H},
	{SO_DOWN_TRUNK_RESET_1_L_OUT,	      SA5290x_OUT, 0, SA5290x_SEL_4, SA5290x_CHANNEL6, H},
	{SO_L_CHILD_LOCK_UNLOCK_OUT,	      SA5290x_OUT, 0, SA5290x_SEL_4, SA5290x_CHANNEL7, H},
    {SO_L_CHILD_LOCK_LOCK_OUT,            SA5290x_OUT, 0, SA5290x_SEL_4, SA5290x_CHANNEL8, H},

	//CS_92108_7, TMI872x
	{SO_HB_RES2_P_OUT,	                  TMM872x_OUT, 0, TMM872x_SEL_3, TMM872x_CHANNEL1, H},
	{SO_HB_RES2_N_OUT,	                  TMM872x_OUT, 0, TMM872x_SEL_3, TMM872x_CHANNEL2, H},
	{SO_HB_RES3_P_OUT,	                  TMM872x_OUT, 0, TMM872x_SEL_3, TMM872x_CHANNEL3, H},
	{SO_HB_RES3_N_OUT,	                  TMM872x_OUT, 0, TMM872x_SEL_3, TMM872x_CHANNEL4, H},
	{SO_HB_RES4_P_OUT,			          TMM872x_OUT, 0, TMM872x_SEL_3, TMM872x_CHANNEL5, H},
	{SO_HB_RES4_N_OUT,			          TMM872x_OUT, 0, TMM872x_SEL_3, TMM872x_CHANNEL6, H},
	{SO_HB_RES5_P_OUT,			          TMM872x_OUT, 0, TMM872x_SEL_3, TMM872x_CHANNEL7, H},
	{SO_HB_RES5_N_OUT,			          TMM872x_OUT, 0, TMM872x_SEL_3, TMM872x_CHANNEL8, H},

    //CS_HSD_1
	{SO_LR_POS_LAMP_OUT,	              HSD_OUT, 0,  HSD_Nxp_SEL_1, HSD_Nxp_CHANNEL1, H},
	{SO_RR_POS_LAMP_OUT,	              HSD_OUT, 0,  HSD_Nxp_SEL_1, HSD_Nxp_CHANNEL2, H},
	{SO_L_BRAKE_LIGHT_OUT,	              HSD_OUT, 0,  HSD_Nxp_SEL_1, HSD_Nxp_CHANNEL3, H},
	{SO_R_BRAKE_LIGHT_OUT,	              HSD_OUT, 0,  HSD_Nxp_SEL_1, HSD_Nxp_CHANNEL4, H},

    //CS_HSD_2
	{SO_L_REVERSE_LIGHT_OUT,	          HSD_OUT, 0,  HSD_Nxp_SEL_2, HSD_Nxp_CHANNEL1, H},
	{SO_R_REVERSE_LIGHT_OUT,	          HSD_OUT, 0,  HSD_Nxp_SEL_2, HSD_Nxp_CHANNEL2, H},
	{SO_LR_TURN_LIGHT_OUT,	              HSD_OUT, 0,  HSD_Nxp_SEL_2, HSD_Nxp_CHANNEL3, H},
	{SO_RR_TURN_LIGHT_OUT,	              HSD_OUT, 0,  HSD_Nxp_SEL_2, HSD_Nxp_CHANNEL4, H},

    //CS_HSD_3
	{SO_ACCELERATOR_PEDAL_CARPET_LAMP_OUT,	       HSD_OUT, 0,  HSD_Nxp_SEL_3, HSD_Nxp_CHANNEL1, H},
	{SO_BRAKE_PEDAL_CARPET_LAMP_OUT,	           HSD_OUT, 0,  HSD_Nxp_SEL_3, HSD_Nxp_CHANNEL2, H},
	{SO_TRUNK_LAMP_OUT,	                           HSD_OUT, 0,  HSD_Nxp_SEL_3, HSD_Nxp_CHANNEL3, H},
	{SO_LICENSE_LAMP_OUT,	                       HSD_OUT, 0,  HSD_Nxp_SEL_3, HSD_Nxp_CHANNEL4, H},
	{SO_HSD_RESERVED_1_OUT,	                       HSD_OUT, 0,  HSD_Nxp_SEL_3, HSD_Nxp_CHANNEL5, H},

	//CS_HSD_4
	{SO_HIGH_BRAKE_LIGHT_OUT,	          HSD_OUT, 0,  HSD_Nxp_SEL_4, HSD_Nxp_CHANNEL1, H},
	{SO_TOWBAR_BRAKE_LIGHT_OUT,	          HSD_OUT, 0,  HSD_Nxp_SEL_4, HSD_Nxp_CHANNEL2, H},
	{SO_LR_FOG_OUT,	                      HSD_OUT, 0,  HSD_Nxp_SEL_4, HSD_Nxp_CHANNEL3, H},
	{SO_RR_FOG_OUT,	                      HSD_OUT, 0,  HSD_Nxp_SEL_4, HSD_Nxp_CHANNEL4, H},
	{SO_TOWBAR_REVERSE_LIGHT_OUT,	      HSD_OUT, 0,  HSD_Nxp_SEL_4, HSD_Nxp_CHANNEL5, H},

	//CS_HSD_5
	{SO_TOWBAR_L_TURN_LIGHT_OUT,	      HSD_OUT, 0,  HSD_Nxp_SEL_5, HSD_Nxp_CHANNEL1, H},
	{SO_TOWBAR_L_POS_LAMP_OUT,	          HSD_OUT, 0,  HSD_Nxp_SEL_5, HSD_Nxp_CHANNEL2, H},
	{SO_TOWBAR_R_POS_LAMP_OUT,	          HSD_OUT, 0,  HSD_Nxp_SEL_5, HSD_Nxp_CHANNEL3, H},
	{SO_TOWBAR_R_TURN_LIGHT_OUT,	      HSD_OUT, 0,  HSD_Nxp_SEL_5, HSD_Nxp_CHANNEL4, H},
	{SO_TOWBAR_R_FOG_OUT,	              HSD_OUT, 0,  HSD_Nxp_SEL_5, HSD_Nxp_CHANNEL5, H},

	//MCU
	{SO_MCU_PWM_1_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD0O2_MCU_PWM_1, H},
	{SO_MCU_PWM_2_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD0O8_MCU_PWM_2, H},
	{SO_MCU_PWM_3_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmDiagChannel_PWGC10O_MCU_PWM_3, H},
	{SO_MCU_PWM_4_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmDiagChannel_PWGC15O_MCU_PWM_4, H},
	{SO_MCU_PWM_5_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD0O5_MCU_PWM_5, H},
	{SO_MCU_PWM_6_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD0O3_MCU_PWM_6, H},
	{SO_MCU_PWM_7_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD0O1_MCU_PWM_7, H},
	{SO_MCU_PWM_8_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD0O4_MCU_PWM_8, H},
    {SO_MCU_PWM_9_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD1O8_MCU_PWM_9, H},
	{SO_MCU_PWM_10_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD1O9_MCU_PWM_10, H},
	{SO_MCU_PWM_11_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD1O10_MCU_PWM_11, H},
	{SO_MCU_PWM_12_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD1O6_MCU_PWM_12, H},
	{SO_MCU_PWM_13_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD1O1_MCU_PWM_13, H},
	{SO_MCU_PWM_14_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD1O2_MCU_PWM_14, H},
	{SO_MCU_PWM_15_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD1O3_MCU_PWM_15, H},	   
    {SO_MCU_PWM_23_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD1O13_MCU_PWM_23, H},
	{SO_MCU_PWM_24_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD1O14_MCU_PWM_24, H},	
	{SO_MCU_PWM_25_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmDiagChannel_PWGC83O_MCU_PWM_25, H},
	{SO_MCU_PWM_26_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmDiagChannel_PWGC82O_MCU_PWM_26, H},
	{SO_MCU_PWM_27_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmDiagChannel_PWGC81O_MCU_PWM_27, H},
    {SO_MCU_PWM_28_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD1O7_MCU_PWM_28, H},
	{SO_MCU_PWM_16_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD1O4_MCU_PWM_16, H},
	{SO_MCU_PWM_17_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD0O6_MCU_PWM_17, H},
	{SO_MCU_PWM_21_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD1O11_MCU_PWM_21, H},
	{SO_MCU_PWM_18_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD0O7_MCU_PWM_18, H},
	{SO_MCU_PWM_19_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD0O9_MCU_PWM_19, H},
	{SO_MCU_PWM_20_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD1O5_MCU_PWM_20, H},
	{SO_MCU_PWM_22_OUT,		              PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD1O12_MCU_PWM_22, H},

    {SO_HSD_CLK_5V_OUT,	                  PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUD2O6_HSD_CLK_5V, H},
    {SO_RL_SEAT_CUSHION_VENT_OUT,		  PWM_OUT, 0, 0, PwmConf_PwmDiagChannel_PWGC31O_RL_SEAT_CUSHION_VENT_OUT, H},
    {SO_RR_SEAT_CUSHION_VENT_OUT,		  PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUJ3O3_RR_SEAT_CUSHION_VENT_OUT, H},
    {SO_RL_SEAT_BACKREST_VENT_OUT,		  PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUJ3O2_RL_SEAT_BACKREST_VENT_OUT, H},
    {SO_RR_SEAT_BACKREST_VENT_OUT,		  PWM_OUT, 0, 0, PwmConf_PwmChannel_TAUJ3O1_RR_SEAT_BACKREST_VENT_OUT, H},
    {SO_BACKUP_SW_OUT,	                  MCU_OUT, 0, PORT_BACKUP_SW_OUT ,PIN_BACKUP_SW_OUT ,  H},
    {SO_RST_HSD_1_OUT,	                  MCU_OUT, 0, PORT_RST_HSD_1_OUT ,PIN_RST_HSD_1_OUT ,  H},
    {SO_U2A_RST_YUNTU_OUT,	              MCU_OUT, 0, PORT_2   ,0  ,  H},
    {SO_LR_WIN_AC_OUT,	                  MCU_OUT, 0, PORT_LR_WIN_AC_OUT ,PIN_LR_WIN_AC_OUT ,  H},
    {SO_RR_WIN_AC_OUT,	                  MCU_OUT, 0, PORT_RR_WIN_AC_OUT ,PIN_RR_WIN_AC_OUT ,  H},

    //SLAVE    
	{SO_R_WIN_HEAT_RELAY_OUT,	          YTM32_DIGITAL_OUT, 0, YTM32_SEL_1, 0, H},
	{SO_RL_SEAT_BACKREST_HEAT_OUT,	      YTM32_DIGITAL_OUT, 0, YTM32_SEL_1, 1, H},
	{SO_LSD_RES1_OUT,	                  YTM32_DIGITAL_OUT, 0, YTM32_SEL_1, 2, H},
	{SO_LSD_RES3_OUT,	                  YTM32_DIGITAL_OUT, 0, YTM32_SEL_1, 3, H},
	{SO_LSD_RES2_OUT,	                  YTM32_DIGITAL_OUT, 0, YTM32_SEL_1, 4, H},
	{SO_POWER_5V_EN_OUT,	              YTM32_DIGITAL_OUT, 0, YTM32_SEL_1, 5, H},
	{SO_H_B_RES2_OUT,	                  YTM32_DIGITAL_OUT, 0, YTM32_SEL_1, 6, H},
    {SO_H_B_RES1_OUT,	                  YTM32_DIGITAL_OUT, 0, YTM32_SEL_1, 7, H},
    
	{SO_RL_SEAT_CUSHION_HEAT_OUT,	      YTM32_DIGITAL_OUT, 0, YTM32_SEL_1, 8, H},
	{SO_RM_SEAT_CUSHION_HEAT_OUT,	      YTM32_DIGITAL_OUT, 0, YTM32_SEL_1, 9, H},
	{SO_RR_SEAT_BACKREST_HEAT_OUT,	      YTM32_DIGITAL_OUT, 0, YTM32_SEL_1, 10,H},
	{SO_RR_SEAT_CUSHION_HEAT_OUT,	      YTM32_DIGITAL_OUT, 0, YTM32_SEL_1, 11,H},
        
	{SO_MCU_PWM_7100_1_OUT,	              YTM32_PWM_OUT,     0, YTM32_SEL_1, 0, H},



};

/*************************end of hwa_outputs_Cfg.c**********************************/

/******************************************************************************
 Revision Notes:

For each change to this file, be sure to record:
1. Who made the change and when the change was made.
2. Why the change was made and the intended result.

  Date     By     Reason For Change
mm/dd/yy  XXX     -----------------



******************************************************************************/
