#include "Hwa_Io_Gen.h"   
#include "hwa_outputs_itf.h"
#include "hwa_eep_data.h"
#include "hwa_eep.h"
#include "CanIf_Cfg.h"
#include "app_canTest.h"

static UINT8 s_au8_inputData0[8] = {0};
static UINT8 s_au8_inputData1[8] = {0};
static UINT8 s_au8_inputData2[8] = {0};

UINT8 u8_ioctrl_test_msg[88] = {0};

//V_DEF_FUNC(extern, Can_ReturnType, APPL_CODE) Appl_GenericPrecopy( uint8 Controller, Can_IdType ID, uint8 DataLength, Can_DataPtrType DataPtr )
//{
//   Test_Appl_GenericPrecopy(Controller, ID, DataLength, DataPtr);

//   return CAN_OK;
//}


Can_ReturnType Test_Appl_GenericPrecopy( uint8 Controller, Can_IdType ID, uint8 DataLength, Can_DataPtrType DataPtr )
{
#ifdef IO_TEST

    if(Controller == CanConf_CanController_CT_BAIC_B70KS_EP1_VDC_BUS_Matrix_CANFD_V3_1_1_20260424_beb35d52)
	{
		HWA_IO_Test_Message_Received_Callout(ID, DataPtr, DataLength);			
	}

#endif

    return CAN_OK;
}

void HWA_IO_Test_Message_Received_Callout(Can_IdType CanRxPduId, Can_DataPtrType PduInfoPtr, UINT8 DataLength)
{
#ifdef IO_TEST

    if((CanRxPduId == 0x5F3) && (DataLength == 8))//CAN
        {
            memcpy(&u8_ioctrl_test_msg[0], PduInfoPtr, DataLength);
        }
		if((CanRxPduId == 0x5F4) && (DataLength == 8))//CAN
        {
            memcpy(&u8_ioctrl_test_msg[8], PduInfoPtr, DataLength);
        }
		if((CanRxPduId == 0x5F5) && (DataLength == 8))//CAN
        {
            memcpy(&u8_ioctrl_test_msg[16], PduInfoPtr, DataLength);
        }
		if((CanRxPduId == 0x5F6) && (DataLength == 8))//CAN
        {
            memcpy(&u8_ioctrl_test_msg[24], PduInfoPtr, DataLength);
        }
		if((CanRxPduId == 0x5F7) && (DataLength == 8))//CAN
        {
            memcpy(&u8_ioctrl_test_msg[32], PduInfoPtr, DataLength);
        }
		if((CanRxPduId == 0x5F8) && (DataLength == 8))//CAN
        {
            memcpy(&u8_ioctrl_test_msg[40], PduInfoPtr, DataLength);
        }
		if((CanRxPduId == 0x5F9) && (DataLength == 8))//CAN
        {
            memcpy(&u8_ioctrl_test_msg[48], PduInfoPtr, DataLength);
        }
		if((CanRxPduId == 0x5FA) && (DataLength == 8))//CAN
        {
            memcpy(&u8_ioctrl_test_msg[56], PduInfoPtr, DataLength);
        }
		if((CanRxPduId == 0x5FB) && (DataLength == 8))//CAN
        {
            memcpy(&u8_ioctrl_test_msg[64], PduInfoPtr, DataLength);
        }
		if((CanRxPduId == 0x5FC) && (DataLength == 8))//CAN
        {
            memcpy(&u8_ioctrl_test_msg[72], PduInfoPtr, DataLength);
        }
		if((CanRxPduId == 0x5FE) && (DataLength == 8))//CAN
        {
            memcpy(&u8_ioctrl_test_msg[80], PduInfoPtr, DataLength);
        }


#endif
}




 void HWA_vTestInput(void) 
{ 
    UINT8 u8_intputData0[8]={0,0,0,0,0,0,0,0};
	UINT8 u8_intputData1[8]={0,0,0,0,0,0,0,0}; 
	UINT8 u8_intputData2[8]={0,0,0,0,0,0,0,0}; 
	UINT8 i = 0;    

    (void) memset(s_au8_inputData0, 0x00, sizeof(s_au8_inputData0));
    (void) memset(s_au8_inputData1, 0x00, sizeof(s_au8_inputData1));
    (void) memset(s_au8_inputData2, 0x00, sizeof(s_au8_inputData2));
    
// Byte 0
    u8_intputData0[0] ^=  HWA_GetInput(SI_DI_RES_1_IN)                  << 0;    //   
	u8_intputData0[0] ^=  HWA_GetInput(SI_DI_RES_3_IN)                  << 1;    // 
	u8_intputData0[0] ^=  HWA_GetInput(SI_DI_RES_2_IN)                  << 2;    //
	u8_intputData0[0] ^=  HWA_GetInput(SI_DI_RES_4_IN)                  << 3;    // 
	u8_intputData0[0] ^=  HWA_GetInput(SI_Slave_DOWN_TRUNK_PAWL_1_IN)   << 4;    //  
	u8_intputData0[0] ^=  HWA_GetInput(SI_Slave_UP_TRUNK_PAWL_IN)       << 5;    //
	u8_intputData0[0] ^=  HWA_GetInput(SI_Slave_UP_TRUNK_LATCH_IN)      << 6;    // 
	u8_intputData0[0] ^=  HWA_GetInput(SI_Slave_DOWN_TRUNK_OPEN_2_R_IN) << 7;    //
// Byte 1
    u8_intputData0[1] ^=  HWA_GetInput(SI_R_SEAT_FOLD_SW_IN)            << 0;    //  
	u8_intputData0[1] ^=  HWA_GetInput(SI_LR_TURN_LIGHT_FB_IN)          << 1;    //  
	u8_intputData0[1] ^=  HWA_GetInput(SI_CHARGING_FLAP_HOOD_LOCK_IN)   << 2;    //   
	u8_intputData0[1] ^=  HWA_GetInput(SI_HOOD_LOCK_ON_IN)              << 3;    //    
	u8_intputData0[1] ^=  HWA_GetInput(SI_RR_TURN_LIGHT_FB_IN)          << 4;    //   
	u8_intputData0[1] ^=  HWA_GetInput(SI_HOOD_LOCK_NC_IN)              << 5;    //   
	u8_intputData0[1] ^=  HWA_GetInput(SI_R_CHILD_LOCK_STA_FB_IN)       << 6;    //    
	u8_intputData0[1] ^=  HWA_GetInput(SI_CHARGING_FLAP_FB_IN)          << 7;    // 
// Byte 2
    u8_intputData0[2] ^=  HWA_GetInput(SI_L_CHILD_LOCK_STA_FB_IN)       << 0;    //  
	u8_intputData0[2] ^=  HWA_GetInput(SI_LR_DOOR_FB_IN)                << 1;    //  
	u8_intputData0[2] ^=  HWA_GetInput(SI_Slave_DOWN_TRUNK_RESET_2_IN)  << 2;    //   
	u8_intputData0[2] ^=  HWA_GetInput(SI_Slave_DOWN_TRUNK_RESET_1_IN)  << 3;    //    
	u8_intputData0[2] ^=  HWA_GetInput(SI_Slave_DOWN_TRUNK_OPEN_1_L_IN) << 4;    //   
	u8_intputData0[2] ^=  HWA_GetInput(SI_Slave_UP_TRUNK_RESET_IN)      << 5;    //   
	u8_intputData0[2] ^=  HWA_GetInput(SI_Slave_IGN_FB_IN)              << 6;    //    
	u8_intputData0[2] ^=  HWA_GetInput(SI_Slave_DOWN_TRUNK_PAWL_2_IN)   << 7;    // 
	// Byte 3
    u8_intputData0[3] ^=  HWA_GetInput(SI_RR_DOOR_FB_IN)                << 0;    //  
	u8_intputData0[3] ^=  HWA_GetInput(SI_DOWN_TRUNK_IN_SW_IN)          << 1;    //  
	u8_intputData0[3] ^=  HWA_GetInput(SI_UP_TRUNK_OUT_SW_IN)           << 2;    //   
	u8_intputData0[3] ^=  HWA_GetInput(SI_UP_TRUNK_IN_SW_IN)            << 3;    //    
	u8_intputData0[3] ^=  HWA_GetInput(SI_DOWN_TRUNK_RESET_1_IN)        << 4;    //   
	u8_intputData0[3] ^=  HWA_GetInput(SI_DOWN_TRUNK_PAWL_1_IN)         << 5;    //   
	u8_intputData0[3] ^=  HWA_GetInput(SI_UP_TRUNK_LATCH_IN)            << 6;    //    
	u8_intputData0[3] ^=  HWA_GetInput(SI_UP_TRUNK_PAWL_IN)             << 7;    // 
	// Byte 4
    u8_intputData0[4] ^=  HWA_GetInput(SI_UP_TRUNK_RESET_IN)            << 0;    //  
	u8_intputData0[4] ^=  HWA_GetInput(SI_DOWN_TRUNK_OPEN_2_R_IN)       << 1;    //  
	u8_intputData0[4] ^=  HWA_GetInput(SI_DOWN_TRUNK_RESET_2_IN)        << 2;    //   
	u8_intputData0[4] ^=  HWA_GetInput(SI_DOWN_TRUNK_PAWL_2_IN)         << 3;    //    
	u8_intputData0[4] ^=  HWA_GetInput(SI_DOWN_TRUNK_OPEN_1_L_IN)       << 4;    //   
	u8_intputData0[4] ^=  HWA_GetInput(SI_IGN_FB_IN)                    << 5;    //   
	u8_intputData0[4] ^=  HWA_GetInput(SI_R_WIPER_PARK_IN)              << 6;    //    
//	u8_intputData0[4] ^=  HWA_GetInput(SI_TURN_LEFT_LANE_IN)            << 7;    // 

    // Byte 5
    u8_intputData0[5] ^=  HWA_GetInput(SI_FUEL_CAP_STA_ON_5V_IN)        << 0;    //  
	u8_intputData0[5] ^=  HWA_GetInput(SI_FUEL_CAP_STA_OFF_5V_IN)       << 1;    //  
//	u8_intputData0[5] ^=  HWA_GetInput(SI_DOWN_TRUNK_RESET_2_IN)        << 2;    //   
//	u8_intputData0[5] ^=  HWA_GetInput(SI_DOWN_TRUNK_PAWL_2_IN)         << 3;    //    
//	u8_intputData0[5] ^=  HWA_GetInput(SI_DOWN_TRUNK_OPEN_1_L_IN)       << 4;    //   
//	u8_intputData0[5] ^=  HWA_GetInput(SI_IGN_FB_IN)                    << 5;    //   
//	u8_intputData0[5] ^=  HWA_GetInput(SI_R_WIPER_PARK_IN)              << 6;    //    
//	u8_intputData0[5] ^=  HWA_GetInput(SI_TURN_LEFT_LANE_IN)            << 7;    // 

    for(i = 0; i < 8; i++)
	{
		s_au8_inputData0[i] = u8_intputData0[i];
		s_au8_inputData1[i] = u8_intputData1[i];
		s_au8_inputData2[i] = u8_intputData2[i];
	}
    
} 



void HWA_vTestOutput(void)
{ 
    HWA_SetOutput(SO_MCU_PWM_1_OUT,             u8_ioctrl_test_msg[0]);
    HWA_SetOutput(SO_MCU_PWM_2_OUT,             u8_ioctrl_test_msg[1]);
    HWA_SetOutput(SO_MCU_PWM_3_OUT,             u8_ioctrl_test_msg[2]);
    HWA_SetOutput(SO_MCU_PWM_4_OUT,             u8_ioctrl_test_msg[3]);
    HWA_SetOutput(SO_MCU_PWM_5_OUT,             u8_ioctrl_test_msg[4]);
    HWA_SetOutput(SO_MCU_PWM_6_OUT,             u8_ioctrl_test_msg[5]);
    HWA_SetOutput(SO_MCU_PWM_7_OUT,             u8_ioctrl_test_msg[6]);
    HWA_SetOutput(SO_MCU_PWM_8_OUT,             u8_ioctrl_test_msg[7]);
    HWA_SetOutput(SO_MCU_PWM_9_OUT,             u8_ioctrl_test_msg[8]);
    HWA_SetOutput(SO_MCU_PWM_10_OUT,            u8_ioctrl_test_msg[9]);
    HWA_SetOutput(SO_MCU_PWM_11_OUT,            u8_ioctrl_test_msg[10]);
    HWA_SetOutput(SO_MCU_PWM_12_OUT,            u8_ioctrl_test_msg[11]);
    HWA_SetOutput(SO_MCU_PWM_13_OUT,            u8_ioctrl_test_msg[12]);
    HWA_SetOutput(SO_MCU_PWM_14_OUT,            u8_ioctrl_test_msg[13]);
    HWA_SetOutput(SO_MCU_PWM_15_OUT,            u8_ioctrl_test_msg[14]);
    HWA_SetOutput(SO_MCU_PWM_16_OUT,            u8_ioctrl_test_msg[15]);
    HWA_SetOutput(SO_MCU_PWM_17_OUT,            u8_ioctrl_test_msg[16]);
    HWA_SetOutput(SO_MCU_PWM_18_OUT,            u8_ioctrl_test_msg[17]);
    HWA_SetOutput(SO_MCU_PWM_19_OUT,            u8_ioctrl_test_msg[18]);
    HWA_SetOutput(SO_MCU_PWM_20_OUT,            u8_ioctrl_test_msg[19]);
    HWA_SetOutput(SO_MCU_PWM_21_OUT,            u8_ioctrl_test_msg[20]);
    HWA_SetOutput(SO_MCU_PWM_22_OUT,            u8_ioctrl_test_msg[21]);
    HWA_SetOutput(SO_MCU_PWM_23_OUT,            u8_ioctrl_test_msg[22]);
    HWA_SetOutput(SO_MCU_PWM_24_OUT,            u8_ioctrl_test_msg[23]);
    HWA_SetOutput(SO_MCU_PWM_25_OUT,            u8_ioctrl_test_msg[24]);
    HWA_SetOutput(SO_MCU_PWM_26_OUT,            u8_ioctrl_test_msg[25]);
    HWA_SetOutput(SO_MCU_PWM_27_OUT,            u8_ioctrl_test_msg[26]);
    HWA_SetOutput(SO_MCU_PWM_28_OUT,            u8_ioctrl_test_msg[27]);
    HWA_SetOutput(SO_MCU_PWM_7100_1_OUT,        u8_ioctrl_test_msg[28]);
    HWA_SetOutput(SO_RL_SEAT_CUSHION_VENT_OUT,  u8_ioctrl_test_msg[29]);
    HWA_SetOutput(SO_RR_SEAT_CUSHION_VENT_OUT,  u8_ioctrl_test_msg[30]);
    HWA_SetOutput(SO_RL_SEAT_BACKREST_VENT_OUT, u8_ioctrl_test_msg[31]);
    HWA_SetOutput(SO_RR_SEAT_BACKREST_VENT_OUT, u8_ioctrl_test_msg[32]);
//    HWA_SetOutput(SO_RL_SEAT_CUSHION_HEAT_OUT,  u8_ioctrl_test_msg[33]);
//    HWA_SetOutput(SO_RM_SEAT_CUSHION_HEAT_OUT,  u8_ioctrl_test_msg[34]);
//    HWA_SetOutput(SO_RR_SEAT_BACKREST_HEAT_OUT, u8_ioctrl_test_msg[35]);
//    HWA_SetOutput(SO_RR_SEAT_CUSHION_HEAT_OUT,  u8_ioctrl_test_msg[36]);
    HWA_SetOutput(SO_CHARGE_LED_R_OUT,          u8_ioctrl_test_msg[37]);
    HWA_SetOutput(SO_CHARGE_LED_G_OUT,          u8_ioctrl_test_msg[38]);
    HWA_SetOutput(SO_CHARGE_LED_B_OUT,          u8_ioctrl_test_msg[39]);

    HWA_SetOutput(SO_LR_WIN_UP_OUT,            (u8_ioctrl_test_msg[40]&0x01)>>0);
    HWA_SetOutput(SO_LR_WIN_DOWN_OUT,          (u8_ioctrl_test_msg[40]&0x02)>>1);
    HWA_SetOutput(SO_LR_DOOR_LOCK_OUT,         (u8_ioctrl_test_msg[40]&0x04)>>2);
    HWA_SetOutput(SO_LR_DOOR_UNLOCK_OUT,       (u8_ioctrl_test_msg[40]&0x08)>>3);
    HWA_SetOutput(SO_CHARGING_FLAP_UNLOCK_OUT, (u8_ioctrl_test_msg[40]&0x10)>>4);
    HWA_SetOutput(SO_CHARGING_FLAP_LOCK_OUT,   (u8_ioctrl_test_msg[40]&0x20)>>5);
    HWA_SetOutput(SO_RR_DOOR_UNLOCK_OUT,       (u8_ioctrl_test_msg[40]&0x40)>>6);
    HWA_SetOutput(SO_RR_DOOR_LOCK_OUT,         (u8_ioctrl_test_msg[40]&0x80)>>7);

    HWA_SetOutput(SO_RR_WIN_UP_OUT,            (u8_ioctrl_test_msg[41]&0x01)>>0);
    HWA_SetOutput(SO_RR_WIN_DOWN_OUT,          (u8_ioctrl_test_msg[41]&0x02)>>1);
    HWA_SetOutput(SO_FUEL_CAP_LOCK_OUT,        (u8_ioctrl_test_msg[41]&0x04)>>2);
    HWA_SetOutput(SO_FUEL_CAP_UNLOCK_OUT,      (u8_ioctrl_test_msg[41]&0x08)>>3);
    HWA_SetOutput(SO_DOWN_TRUNK_RESET_2_OUT,   (u8_ioctrl_test_msg[41]&0x10)>>4);
    HWA_SetOutput(SO_DOWN_TRUNK_LATCH_2_OUT,   (u8_ioctrl_test_msg[41]&0x20)>>5);
    HWA_SetOutput(SO_R_WIPER_LOW_SPEED_OUT,    (u8_ioctrl_test_msg[41]&0x40)>>6);
    HWA_SetOutput(SO_HSD_RES1_OUT,             (u8_ioctrl_test_msg[41]&0x80)>>7);

    HWA_SetOutput(SO_ACCELERATOR_PEDAL_IN_OUT, (u8_ioctrl_test_msg[42]&0x01)>>0);
    HWA_SetOutput(SO_ACCELERATOR_PEDAL_OUT_OUT,(u8_ioctrl_test_msg[42]&0x02)>>1);
    HWA_SetOutput(SO_UP_TRUNK_LATCH_OUT,       (u8_ioctrl_test_msg[42]&0x04)>>2);
    HWA_SetOutput(SO_UP_TRUNK_RESET_OUT,       (u8_ioctrl_test_msg[42]&0x08)>>3);
    HWA_SetOutput(SO_DOWN_TRUNK_N_OUT,         (u8_ioctrl_test_msg[42]&0x10)>>4);
    HWA_SetOutput(SO_DOWN_TRUNK_P_OUT,         (u8_ioctrl_test_msg[42]&0x20)>>5);
    HWA_SetOutput(SO_TOWBAR_P_OUT,             (u8_ioctrl_test_msg[42]&0x40)>>6);
    HWA_SetOutput(SO_TOWBAR_N_OUT,             (u8_ioctrl_test_msg[42]&0x80)>>7);

    HWA_SetOutput(SO_UP_TRUNK_L_POLES_P_OUT,   (u8_ioctrl_test_msg[43]&0x01)>>0);
    HWA_SetOutput(SO_UP_TRUNK_L_POLES_N_OUT,   (u8_ioctrl_test_msg[43]&0x02)>>1);
    HWA_SetOutput(SO_RL_HEADREST_P_OUT,        (u8_ioctrl_test_msg[43]&0x04)>>2);
    HWA_SetOutput(SO_RL_HEADREST_N_OUT,        (u8_ioctrl_test_msg[43]&0x08)>>3);
    HWA_SetOutput(SO_RR_SEAT_BACKREST_ADJUST_F_OUT,      (u8_ioctrl_test_msg[43]&0x10)>>4);
    HWA_SetOutput(SO_RR_SEAT_BACKREST_ADJUST_B_OUT,      (u8_ioctrl_test_msg[43]&0x20)>>5);
    HWA_SetOutput(SO_RL_SEAT_CUSHION_ADJUST_F_OUT,       (u8_ioctrl_test_msg[43]&0x40)>>6);
    HWA_SetOutput(SO_RL_SEAT_CUSHION_ADJUST_B_OUT,       (u8_ioctrl_test_msg[43]&0x80)>>7);


    HWA_SetOutput(SO_UP_TRUNK_R_POLES_N_OUT,   (u8_ioctrl_test_msg[44]&0x01)>>0);
    HWA_SetOutput(SO_UP_TRUNK_R_POLES_P_OUT,   (u8_ioctrl_test_msg[44]&0x02)>>1);
    HWA_SetOutput(SO_RR_HEADREST_P_OUT,        (u8_ioctrl_test_msg[44]&0x04)>>2);
    HWA_SetOutput(SO_RR_HEADREST_N_OUT,        (u8_ioctrl_test_msg[44]&0x08)>>3);
    HWA_SetOutput(SO_RL_SEAT_BACKREST_ADJUST_F_OUT,      (u8_ioctrl_test_msg[44]&0x10)>>4);
    HWA_SetOutput(SO_RL_SEAT_BACKREST_ADJUST_B_OUT,      (u8_ioctrl_test_msg[44]&0x20)>>5);
    HWA_SetOutput(SO_RR_SEAT_CUSHION_ADJUST_F_OUT,       (u8_ioctrl_test_msg[44]&0x40)>>6);
    HWA_SetOutput(SO_RR_SEAT_CUSHION_ADJUST_B_OUT,       (u8_ioctrl_test_msg[44]&0x80)>>7);

    HWA_SetOutput(SO_BRAKE_PEDAL_IN_OUT,       (u8_ioctrl_test_msg[45]&0x01)>>0);
    HWA_SetOutput(SO_BRAKE_PEDAL_OUT_OUT,      (u8_ioctrl_test_msg[45]&0x02)>>1);
    HWA_SetOutput(SO_R_CHILD_LOCK_UNLOCK_OUT,  (u8_ioctrl_test_msg[45]&0x04)>>2);
    HWA_SetOutput(SO_R_CHILD_LOCK_LOCK_OUT,    (u8_ioctrl_test_msg[45]&0x08)>>3);
    HWA_SetOutput(SO_DOWN_TRUNK_RESET_2_R_OUT, (u8_ioctrl_test_msg[45]&0x10)>>4);
    HWA_SetOutput(SO_DOWN_TRUNK_RESET_1_L_OUT, (u8_ioctrl_test_msg[45]&0x20)>>5);
    HWA_SetOutput(SO_L_CHILD_LOCK_UNLOCK_OUT,  (u8_ioctrl_test_msg[45]&0x40)>>6);
    HWA_SetOutput(SO_L_CHILD_LOCK_LOCK_OUT,    (u8_ioctrl_test_msg[45]&0x80)>>7);

    HWA_SetOutput(SO_HB_RES2_P_OUT,            (u8_ioctrl_test_msg[46]&0x01)>>0);
    HWA_SetOutput(SO_HB_RES2_N_OUT,            (u8_ioctrl_test_msg[46]&0x02)>>1);
    HWA_SetOutput(SO_HB_RES3_P_OUT,            (u8_ioctrl_test_msg[46]&0x04)>>2);
    HWA_SetOutput(SO_HB_RES3_N_OUT,            (u8_ioctrl_test_msg[46]&0x08)>>3);
    HWA_SetOutput(SO_HB_RES4_P_OUT,            (u8_ioctrl_test_msg[46]&0x10)>>4);
    HWA_SetOutput(SO_HB_RES4_N_OUT,            (u8_ioctrl_test_msg[46]&0x20)>>5);
    HWA_SetOutput(SO_HB_RES5_P_OUT,            (u8_ioctrl_test_msg[46]&0x40)>>6);
    HWA_SetOutput(SO_HB_RES5_N_OUT,            (u8_ioctrl_test_msg[46]&0x80)>>7);

//    HWA_SetOutput(SO_CHARGE_LED_R_OUT,         (u8_ioctrl_test_msg[47]&0x01)>>0);
//    HWA_SetOutput(SO_CHARGE_LED_G_OUT,         (u8_ioctrl_test_msg[47]&0x02)>>1);
//    HWA_SetOutput(SO_CHARGE_LED_B_OUT,         (u8_ioctrl_test_msg[47]&0x04)>>2);
    HWA_SetOutput(SO_HALL_PWR_OUT,             (u8_ioctrl_test_msg[47]&0x08)>>3);
    HWA_SetOutput(SO_L_Smart_Driving_Little_Blue_LIGHT_OUT,             (u8_ioctrl_test_msg[47]&0x10)>>4);
    HWA_SetOutput(SO_R_Smart_Driving_Little_Blue_LIGHT_OUT,             (u8_ioctrl_test_msg[47]&0x20)>>5);
    HWA_SetOutput(SO_HB_RES_3_OUT,             (u8_ioctrl_test_msg[47]&0x40)>>6);
    HWA_SetOutput(SO_HB_RES_6_OUT,             (u8_ioctrl_test_msg[47]&0x80)>>7);

    HWA_SetOutput(SO_HB_RES_8_OUT,             (u8_ioctrl_test_msg[48]&0x01)>>0);
    HWA_SetOutput(SO_HB_RES_4_OUT,             (u8_ioctrl_test_msg[48]&0x02)>>1);
    HWA_SetOutput(SO_HB_RES_5_OUT,             (u8_ioctrl_test_msg[48]&0x04)>>2);
    HWA_SetOutput(SO_HB_RES_7_OUT,             (u8_ioctrl_test_msg[48]&0x08)>>3);
    HWA_SetOutput(SO_HB_RES_9_OUT,             (u8_ioctrl_test_msg[48]&0x10)>>4);
    HWA_SetOutput(SO_HB_RES_10_OUT,            (u8_ioctrl_test_msg[48]&0x20)>>5);
    HWA_SetOutput(SO_HB_RES_11_OUT,            (u8_ioctrl_test_msg[48]&0x40)>>6);
    HWA_SetOutput(SO_HB_RES_12_OUT,            (u8_ioctrl_test_msg[48]&0x80)>>7);

    HWA_SetOutput(SO_HB_RES_13_OUT,            (u8_ioctrl_test_msg[49]&0x01)>>0);
    HWA_SetOutput(SO_HB_RES_14_OUT,            (u8_ioctrl_test_msg[49]&0x02)>>1);
    HWA_SetOutput(SO_HB_RES_15_OUT,            (u8_ioctrl_test_msg[49]&0x04)>>2);
    HWA_SetOutput(SO_HB_RES_16_OUT,            (u8_ioctrl_test_msg[49]&0x08)>>3);
    HWA_SetOutput(SO_HB_RES_17_OUT,            (u8_ioctrl_test_msg[49]&0x10)>>4);
    HWA_SetOutput(SO_HB_RES_19_OUT,            (u8_ioctrl_test_msg[49]&0x20)>>5);
    HWA_SetOutput(SO_HB_RES_18_OUT,            (u8_ioctrl_test_msg[49]&0x40)>>6);
    HWA_SetOutput(SO_HB_RES_20_OUT,            (u8_ioctrl_test_msg[49]&0x80)>>7);

    HWA_SetOutput(SO_LR_POS_LAMP_OUT,          (u8_ioctrl_test_msg[50]&0x01)>>0);
    HWA_SetOutput(SO_RR_POS_LAMP_OUT,          (u8_ioctrl_test_msg[50]&0x02)>>1);
    HWA_SetOutput(SO_L_BRAKE_LIGHT_OUT,        (u8_ioctrl_test_msg[50]&0x04)>>2);
    HWA_SetOutput(SO_R_BRAKE_LIGHT_OUT,        (u8_ioctrl_test_msg[50]&0x08)>>3);
    HWA_SetOutput(SO_L_REVERSE_LIGHT_OUT,      (u8_ioctrl_test_msg[50]&0x10)>>4);
    HWA_SetOutput(SO_R_REVERSE_LIGHT_OUT,      (u8_ioctrl_test_msg[50]&0x20)>>5);
    HWA_SetOutput(SO_LR_TURN_LIGHT_OUT,        (u8_ioctrl_test_msg[50]&0x40)>>6);
    HWA_SetOutput(SO_RR_TURN_LIGHT_OUT,        (u8_ioctrl_test_msg[50]&0x80)>>7);

    HWA_SetOutput(SO_ACCELERATOR_PEDAL_CARPET_LAMP_OUT,    (u8_ioctrl_test_msg[51]&0x01)>>0);
    HWA_SetOutput(SO_BRAKE_PEDAL_CARPET_LAMP_OUT,          (u8_ioctrl_test_msg[51]&0x02)>>1);
    HWA_SetOutput(SO_TRUNK_LAMP_OUT,           (u8_ioctrl_test_msg[51]&0x04)>>2);
    HWA_SetOutput(SO_LICENSE_LAMP_OUT,         (u8_ioctrl_test_msg[51]&0x08)>>3);
    HWA_SetOutput(SO_HSD_RESERVED_1_OUT,       (u8_ioctrl_test_msg[51]&0x10)>>4);
    HWA_SetOutput(SO_HIGH_BRAKE_LIGHT_OUT,     (u8_ioctrl_test_msg[51]&0x20)>>5);
    HWA_SetOutput(SO_TOWBAR_BRAKE_LIGHT_OUT,   (u8_ioctrl_test_msg[51]&0x40)>>6);
    HWA_SetOutput(SO_LR_FOG_OUT,               (u8_ioctrl_test_msg[51]&0x80)>>7);

    HWA_SetOutput(SO_RR_FOG_OUT,               (u8_ioctrl_test_msg[52]&0x01)>>0);
    HWA_SetOutput(SO_TOWBAR_REVERSE_LIGHT_OUT, (u8_ioctrl_test_msg[52]&0x02)>>1);
    HWA_SetOutput(SO_TOWBAR_L_TURN_LIGHT_OUT,  (u8_ioctrl_test_msg[52]&0x04)>>2);
    HWA_SetOutput(SO_TOWBAR_L_POS_LAMP_OUT,    (u8_ioctrl_test_msg[52]&0x08)>>3);
    HWA_SetOutput(SO_TOWBAR_R_POS_LAMP_OUT,    (u8_ioctrl_test_msg[52]&0x10)>>4);
    HWA_SetOutput(SO_TOWBAR_R_TURN_LIGHT_OUT,  (u8_ioctrl_test_msg[52]&0x20)>>5);
    HWA_SetOutput(SO_TOWBAR_R_FOG_OUT,         (u8_ioctrl_test_msg[52]&0x40)>>6);
//    HWA_SetOutput(SO_RST_HSD_1_OUT,            (u8_ioctrl_test_msg[52]&0x80)>>7);

    HWA_SetOutput(SO_LR_WIN_AC_OUT,            (u8_ioctrl_test_msg[53]&0x01)>>0);
    HWA_SetOutput(SO_RR_WIN_AC_OUT,            (u8_ioctrl_test_msg[53]&0x02)>>1);
    HWA_SetOutput(SO_U2A_RST_YUNTU_OUT,        (u8_ioctrl_test_msg[53]&0x04)>>2);
    HWA_SetOutput(SO_BACKUP_SW_OUT,            (u8_ioctrl_test_msg[53]&0x08)>>3);
    HWA_SetOutput(SO_R_WIN_HEAT_RELAY_OUT,     (u8_ioctrl_test_msg[53]&0x10)>>4);
    HWA_SetOutput(SO_RL_SEAT_BACKREST_HEAT_OUT,(u8_ioctrl_test_msg[53]&0x20)>>5);
    HWA_SetOutput(SO_LSD_RES1_OUT,             (u8_ioctrl_test_msg[53]&0x40)>>6);
    HWA_SetOutput(SO_LSD_RES3_OUT,             (u8_ioctrl_test_msg[53]&0x80)>>7);

    HWA_SetOutput(SO_LSD_RES2_OUT,             (u8_ioctrl_test_msg[54]&0x01)>>0);
//    HWA_SetOutput(SO_POWER_5V_EN_OUT,          (u8_ioctrl_test_msg[54]&0x02)>>1);
    HWA_SetOutput(SO_H_B_RES2_OUT,             (u8_ioctrl_test_msg[54]&0x04)>>2);
    HWA_SetOutput(SO_H_B_RES1_OUT,             (u8_ioctrl_test_msg[54]&0x08)>>3);
    HWA_SetOutput(SO_RL_SEAT_CUSHION_HEAT_OUT, (u8_ioctrl_test_msg[54]&0x10)>>4);
    HWA_SetOutput(SO_RM_SEAT_CUSHION_HEAT_OUT, (u8_ioctrl_test_msg[54]&0x20)>>5);
    HWA_SetOutput(SO_RR_SEAT_BACKREST_HEAT_OUT,(u8_ioctrl_test_msg[54]&0x40)>>6);
    HWA_SetOutput(SO_RR_SEAT_CUSHION_HEAT_OUT, (u8_ioctrl_test_msg[54]&0x80)>>7);

    
    
} 

UINT8 u8_EEPTestCase = 0;
CONF_tstSysConfig TEST_stSysConfig;
UINT8 AlarmState = 0;
UINT8 LockSrcData[20] = {0};


void app_Test_v_Init( void )
{
    #ifdef IO_TEST
	    (void) memset(u8_ioctrl_test_msg, 0x00, sizeof(u8_ioctrl_test_msg));
    #endif

    #ifdef EEP_TEST
        u8_EEPTestCase = 0;
    #endif
}



void app_Test_v_handler10ms_Core0( void )
{
#ifdef IO_TEST
	HWA_vTestInput();
	HWA_vTestOutput();    
#endif

#ifdef EEP_TEST
	HWA_vEEPTest();
#endif
}

void app_Test_v_handler10ms_Core1( void )
{
#ifdef IO_TEST
	HWA_vTestInput();
	HWA_vTestOutput();
#endif

#ifdef EEP_TEST
	HWA_vEEPTest();
#endif

}

void HWA_vEEPTest(void)
{
    if(*p_eep_initdone == FALSE)
	{
		return;
	}
    switch (u8_EEPTestCase)
    {
        case 0x30:
			(void)memcpy(&TEST_stSysConfig, &(p_eep_data->stSysConfig),sizeof(TEST_stSysConfig));
			u8_EEPTestCase = 0;
			break;
        case 0x31:
			hwa_eepEraseAll();
			u8_EEPTestCase = 0;
			break;
        case 0x32:
			hwa_eepWrite(EEP_ID_stSysConfig, (UINT8*)&TEST_stSysConfig);
			u8_EEPTestCase = 0;
			break;
        case 0x33:
			hwa_eepWrite(EEP_ID_alarmStatus, &AlarmState);
			u8_EEPTestCase = 0;
			break;
        case 0x34:
			(void)hwa_eepWrite(EEP_ID_LockSource, LockSrcData);
			u8_EEPTestCase = 0;
			break;
        default:
			break;
    }
}


void InputMonitor(void)
{
    UINT8 s_au8_inputData0[8]={0,0,0,0,0,0,0,0};
    UINT8 s_au8_inputData1[8]={0,0,0,0,0,0,0,0};
    
    Can_PduType s_pduInfo;    
    s_pduInfo.length = 8;    
    s_pduInfo.swPduHandle = 0;


    s_au8_inputData0[0] |=  HWA_GetInput(SI_DOWN_TRUNK_RESET_1_IN)          << 0;       
	s_au8_inputData0[0] |=  HWA_GetInput(SI_DOWN_TRUNK_PAWL_1_IN)           << 1;        
	s_au8_inputData0[0] |=  HWA_GetInput(SI_UP_TRUNK_LATCH_IN)              << 2;       
	s_au8_inputData0[0] |=  HWA_GetInput(SI_UP_TRUNK_PAWL_IN)               << 3;       
	s_au8_inputData0[0] |=  HWA_GetInput(SI_UP_TRUNK_RESET_IN)              << 4;       
	s_au8_inputData0[0] |=  HWA_GetInput(SI_DOWN_TRUNK_OPEN_2_R_IN)         << 5;         
	s_au8_inputData0[0] |=  HWA_GetInput(SI_DOWN_TRUNK_RESET_2_IN)          << 6;      
	s_au8_inputData0[0] |=  HWA_GetInput(SI_DOWN_TRUNK_PAWL_2_IN)           << 7;  

    s_au8_inputData0[1] |=  HWA_GetInput(SI_DOWN_TRUNK_OPEN_1_L_IN)         << 0;       
	s_au8_inputData0[1] |=  HWA_GetInput(SI_IGN_FB_IN)                      << 1;        
	s_au8_inputData0[1] |=  HWA_GetInput(SI_R_WIPER_PARK_IN)                << 2;       
	s_au8_inputData0[1] |=  HWA_GetInput(SI_DI_RES_1_IN)                    << 3;       
	s_au8_inputData0[1] |=  HWA_GetInput(SI_DI_RES_3_IN)                    << 4;       
	s_au8_inputData0[1] |=  HWA_GetInput(SI_DI_RES_2_IN)                    << 5;         
	s_au8_inputData0[1] |=  HWA_GetInput(SI_DI_RES_4_IN)                    << 6;      
	s_au8_inputData0[1] |=  HWA_GetInput(SI_Slave_DOWN_TRUNK_PAWL_1_IN)     << 7;  

    s_au8_inputData0[2] |=  HWA_GetInput(SI_Slave_UP_TRUNK_PAWL_IN)         << 0;       
	s_au8_inputData0[2] |=  HWA_GetInput(SI_Slave_UP_TRUNK_LATCH_IN)        << 1;        
	s_au8_inputData0[2] |=  HWA_GetInput(SI_Slave_DOWN_TRUNK_OPEN_2_R_IN)   << 2;       
	s_au8_inputData0[2] |=  HWA_GetInput(SI_R_SEAT_FOLD_SW_IN)              << 3;       
	s_au8_inputData0[2] |=  HWA_GetInput(SI_LR_TURN_LIGHT_FB_IN)            << 4;       
	s_au8_inputData0[2] |=  HWA_GetInput(SI_CHARGING_FLAP_HOOD_LOCK_IN)     << 5;         
	s_au8_inputData0[2] |=  HWA_GetInput(SI_HOOD_LOCK_ON_IN)                << 6;      
	s_au8_inputData0[2] |=  HWA_GetInput(SI_RR_TURN_LIGHT_FB_IN)            << 7;  


    s_au8_inputData0[3] |=  HWA_GetInput(SI_HOOD_LOCK_NC_IN)                << 0;       
	s_au8_inputData0[3] |=  HWA_GetInput(SI_R_CHILD_LOCK_STA_FB_IN)         << 1;        
	s_au8_inputData0[3] |=  HWA_GetInput(SI_CHARGING_FLAP_FB_IN)            << 2;       
	s_au8_inputData0[3] |=  HWA_GetInput(SI_L_CHILD_LOCK_STA_FB_IN)         << 3;       
	s_au8_inputData0[3] |=  HWA_GetInput(SI_LR_DOOR_FB_IN)                  << 4;       
	s_au8_inputData0[3] |=  HWA_GetInput(SI_Slave_DOWN_TRUNK_RESET_2_IN)    << 5;         
	s_au8_inputData0[3] |=  HWA_GetInput(SI_Slave_DOWN_TRUNK_RESET_1_IN)    << 6;      
	s_au8_inputData0[3] |=  HWA_GetInput(SI_Slave_DOWN_TRUNK_OPEN_1_L_IN)   << 7; 


    s_au8_inputData0[4] |=  HWA_GetInput(SI_Slave_UP_TRUNK_RESET_IN)        << 0;       
	s_au8_inputData0[4] |=  HWA_GetInput(SI_Slave_IGN_FB_IN)                << 1;        
	s_au8_inputData0[4] |=  HWA_GetInput(SI_Slave_DOWN_TRUNK_PAWL_2_IN)     << 2;       
	s_au8_inputData0[4] |=  HWA_GetInput(SI_RR_DOOR_FB_IN)                  << 3;       
	s_au8_inputData0[4] |=  HWA_GetInput(SI_DOWN_TRUNK_IN_SW_IN)            << 4;       
	s_au8_inputData0[4] |=  HWA_GetInput(SI_UP_TRUNK_OUT_SW_IN)             << 5;         
	s_au8_inputData0[4] |=  HWA_GetInput(SI_UP_TRUNK_IN_SW_IN)              << 6;      
//	s_au8_inputData0[4] |=  HWA_GetInput(SI_Slave_DOWN_TRUNK_LATCH_1_IN)    << 7; 

    s_pduInfo.sdu = s_au8_inputData0;
    s_pduInfo.id = 0x6F0;

    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);
    
}


void OutputMonitor(void)
{
    UINT8 s_au8_outputData0[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_outputData1[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_outputData2[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_outputData3[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_outputData4[8]={0,0,0,0,0,0,0,0}; 

    Can_PduType s_pduInfo;    
    s_pduInfo.length = 8;    
    s_pduInfo.swPduHandle = 0;
    //Byte 0
    s_au8_outputData0[0] |=  HWA_GetOutputStatus(SO_CHARGE_LED_R_OUT)          << 0;  //     
	s_au8_outputData0[0] |=  HWA_GetOutputStatus(SO_CHARGE_LED_G_OUT)          << 1;  //     
	s_au8_outputData0[0] |=  HWA_GetOutputStatus(SO_CHARGE_LED_B_OUT)          << 2;  //     
	s_au8_outputData0[0] |=  HWA_GetOutputStatus(SO_HALL_PWR_OUT)              << 3;  //     
	s_au8_outputData0[0] |=  HWA_GetOutputStatus(SO_L_Smart_Driving_Little_Blue_LIGHT_OUT)              << 4;  //     
	s_au8_outputData0[0] |=  HWA_GetOutputStatus(SO_R_Smart_Driving_Little_Blue_LIGHT_OUT)              << 5;  //     
	s_au8_outputData0[0] |=  HWA_GetOutputStatus(SO_HB_RES_3_OUT)              << 6;  //      
	s_au8_outputData0[0] |=  HWA_GetOutputStatus(SO_HB_RES_6_OUT)              << 7;  // 

    //Byte 1
//	s_au8_outputData0[1] |=  HWA_GetOutputStatus(SO_HB_RES_8_OUT)              << 0;  //     
	s_au8_outputData0[1] |=  HWA_GetOutputStatus(SO_HB_RES_4_OUT)              << 1;  //      
	s_au8_outputData0[1] |=  HWA_GetOutputStatus(SO_HB_RES_5_OUT)              << 2;  //      
	s_au8_outputData0[1] |=  HWA_GetOutputStatus(SO_HB_RES_7_OUT)              << 3;  //      
	s_au8_outputData0[1] |=  HWA_GetOutputStatus(SO_HB_RES_11_OUT)             << 4;  //      
	s_au8_outputData0[1] |=  HWA_GetOutputStatus(SO_HB_RES_9_OUT)              << 5;  //      
	s_au8_outputData0[1] |=  HWA_GetOutputStatus(SO_HB_RES_10_OUT)             << 6;  //      
//	s_au8_outputData0[1] |=  HWA_GetOutputStatus(SO_HB2_RES_8_OUT)             << 7;  //      

	//Byte 2
	s_au8_outputData0[2] |=  HWA_GetOutputStatus(SO_HB_RES_12_OUT)             << 0;  //      
	s_au8_outputData0[2] |=  HWA_GetOutputStatus(SO_HB_RES_13_OUT)             << 1;  //     
	s_au8_outputData0[2] |=  HWA_GetOutputStatus(SO_HB_RES_14_OUT)             << 2;  //      
	s_au8_outputData0[2] |=  HWA_GetOutputStatus(SO_HB_RES_18_OUT)             << 3;  //   
	s_au8_outputData0[2] |=  HWA_GetOutputStatus(SO_HB_RES_15_OUT)             << 4;  //     
	s_au8_outputData0[2] |=  HWA_GetOutputStatus(SO_HB_RES_17_OUT)             << 5;  //      
	s_au8_outputData0[2] |=  HWA_GetOutputStatus(SO_HB_RES_19_OUT)             << 6;  //      
	s_au8_outputData0[2] |=  HWA_GetOutputStatus(SO_HB_RES_16_OUT)             << 7;  //      

	//Byte 3
	s_au8_outputData0[3] |=  HWA_GetOutputStatus(SO_LR_WIN_UP_OUT)             << 0;  //   
	s_au8_outputData0[3] |=  HWA_GetOutputStatus(SO_LR_WIN_DOWN_OUT)           << 1;  //     
	s_au8_outputData0[3] |=  HWA_GetOutputStatus(SO_LR_DOOR_LOCK_OUT)          << 2;  //     
	s_au8_outputData0[3] |=  HWA_GetOutputStatus(SO_LR_DOOR_UNLOCK_OUT)        << 3;  //     
	s_au8_outputData0[3] |=  HWA_GetOutputStatus(SO_L_CHILD_LOCK_UNLOCK_OUT)   << 4;  //    
	s_au8_outputData0[3] |=  HWA_GetOutputStatus(SO_L_CHILD_LOCK_LOCK_OUT)     << 5;  //      
	s_au8_outputData0[3] |=  HWA_GetOutputStatus(SO_FUEL_CAP_LOCK_OUT)         << 6;  //      
	s_au8_outputData0[3] |=  HWA_GetOutputStatus(SO_FUEL_CAP_UNLOCK_OUT)       << 7;  //      

	//Byte 4
	s_au8_outputData0[4] |=  HWA_GetOutputStatus(SO_RR_WIN_UP_OUT)             << 0;  //      
	s_au8_outputData0[4] |=  HWA_GetOutputStatus(SO_RR_WIN_DOWN_OUT)           << 1;  //      
	s_au8_outputData0[4] |=  HWA_GetOutputStatus(SO_RR_DOOR_UNLOCK_OUT)        << 2;  //      
	s_au8_outputData0[4] |=  HWA_GetOutputStatus(SO_RR_DOOR_LOCK_OUT)          << 3;  //      
	s_au8_outputData0[4] |=  HWA_GetOutputStatus(SO_R_CHILD_LOCK_UNLOCK_OUT)   << 4;  //     
	s_au8_outputData0[4] |=  HWA_GetOutputStatus(SO_R_CHILD_LOCK_LOCK_OUT)     << 5;  //      
	s_au8_outputData0[4] |=  HWA_GetOutputStatus(SO_CHARGING_FLAP_UNLOCK_OUT)  << 6;  //      
	s_au8_outputData0[4] |=  HWA_GetOutputStatus(SO_CHARGING_FLAP_LOCK_OUT)    << 7;  //  

    //Byte 5
	s_au8_outputData0[5] |=  HWA_GetOutputStatus(SO_RL_SEAT_BACKREST_ADJUST_B_OUT)      << 0;  //      
	s_au8_outputData0[5] |=  HWA_GetOutputStatus(SO_RL_SEAT_BACKREST_ADJUST_F_OUT)      << 1;  //      
	s_au8_outputData0[5] |=  HWA_GetOutputStatus(SO_RR_SEAT_BACKREST_ADJUST_B_OUT)      << 2;  //      
	s_au8_outputData0[5] |=  HWA_GetOutputStatus(SO_RR_SEAT_BACKREST_ADJUST_F_OUT)      << 3;  //      
	s_au8_outputData0[5] |=  HWA_GetOutputStatus(SO_DOWN_TRUNK_N_OUT)           << 4;  //     
	s_au8_outputData0[5] |=  HWA_GetOutputStatus(SO_DOWN_TRUNK_P_OUT)           << 5;  //      
	s_au8_outputData0[5] |=  HWA_GetOutputStatus(SO_TOWBAR_P_OUT)               << 6;  //      
	s_au8_outputData0[5] |=  HWA_GetOutputStatus(SO_TOWBAR_N_OUT)               << 7;  //  

    //Byte 6
	s_au8_outputData0[6] |=  HWA_GetOutputStatus(SO_UP_TRUNK_L_POLES_P_OUT)     << 0;  //      
	s_au8_outputData0[6] |=  HWA_GetOutputStatus(SO_UP_TRUNK_L_POLES_N_OUT)     << 1;  //      
	s_au8_outputData0[6] |=  HWA_GetOutputStatus(SO_UP_TRUNK_RESET_OUT)         << 2;  //      
	s_au8_outputData0[6] |=  HWA_GetOutputStatus(SO_UP_TRUNK_LATCH_OUT)         << 3;  //      
	s_au8_outputData0[6] |=  HWA_GetOutputStatus(SO_RL_HEADREST_P_OUT)          << 4;  //     
	s_au8_outputData0[6] |=  HWA_GetOutputStatus(SO_RL_HEADREST_N_OUT)          << 5;  //      
	s_au8_outputData0[6] |=  HWA_GetOutputStatus(SO_RL_SEAT_CUSHION_ADJUST_F_OUT)     << 6;  //      
	s_au8_outputData0[6] |=  HWA_GetOutputStatus(SO_RL_SEAT_CUSHION_ADJUST_B_OUT)     << 7;  //  

    //Byte 7
	s_au8_outputData0[7] |=  HWA_GetOutputStatus(SO_UP_TRUNK_R_POLES_N_OUT)           << 0;  //      
	s_au8_outputData0[7] |=  HWA_GetOutputStatus(SO_UP_TRUNK_R_POLES_P_OUT)           << 1;  //      
	s_au8_outputData0[7] |=  HWA_GetOutputStatus(SO_RR_HEADREST_P_OUT)                << 2;  //      
	s_au8_outputData0[7] |=  HWA_GetOutputStatus(SO_RR_HEADREST_N_OUT)                << 3;  //      
	//s_au8_outputData0[7] |=  HWA_GetOutputStatus(SO_DOWN_TRUNK_RESET_1_OUT)           << 4;  //     
	//s_au8_outputData0[7] |=  HWA_GetOutputStatus(SO_DOWN_TRUNK_LATCH_1_OUT)           << 5;  //      
	s_au8_outputData0[7] |=  HWA_GetOutputStatus(SO_RR_SEAT_CUSHION_ADJUST_F_OUT)     << 6;  //      
	s_au8_outputData0[7] |=  HWA_GetOutputStatus(SO_RR_SEAT_CUSHION_ADJUST_B_OUT)     << 7;  //  


    s_pduInfo.sdu = s_au8_outputData0;
    s_pduInfo.id = 0x6F2;

    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);


    //Byte 0
	s_au8_outputData1[0] |=  HWA_GetOutputStatus(SO_DOWN_TRUNK_RESET_2_OUT)            << 0;  //      
	s_au8_outputData1[0] |=  HWA_GetOutputStatus(SO_DOWN_TRUNK_LATCH_2_OUT)            << 1;  //      
	s_au8_outputData1[0] |=  HWA_GetOutputStatus(SO_BRAKE_PEDAL_OUT_OUT)               << 2;  //      
	s_au8_outputData1[0] |=  HWA_GetOutputStatus(SO_BRAKE_PEDAL_IN_OUT)                << 3;  //      
	s_au8_outputData1[0] |=  HWA_GetOutputStatus(SO_ACCELERATOR_PEDAL_OUT_OUT)         << 4;  //     
	s_au8_outputData1[0] |=  HWA_GetOutputStatus(SO_ACCELERATOR_PEDAL_IN_OUT)          << 5;  //      
	s_au8_outputData1[0] |=  HWA_GetOutputStatus(SO_R_WIPER_LOW_SPEED_OUT)             << 6;  //      
	s_au8_outputData1[0] |=  HWA_GetOutputStatus(SO_HSD_RES1_OUT)                      << 7;  //


    //Byte 1
	s_au8_outputData1[1] |=  HWA_GetOutputStatus(SO_HB_RES2_P_OUT)            << 0;  //      
	s_au8_outputData1[1] |=  HWA_GetOutputStatus(SO_HB_RES2_N_OUT)            << 1;  //      
	s_au8_outputData1[1] |=  HWA_GetOutputStatus(SO_HB_RES3_P_OUT)            << 2;  //      
	s_au8_outputData1[1] |=  HWA_GetOutputStatus(SO_HB_RES3_N_OUT)            << 3;  //      
	s_au8_outputData1[1] |=  HWA_GetOutputStatus(SO_HB_RES4_P_OUT)            << 4;  //     
	s_au8_outputData1[1] |=  HWA_GetOutputStatus(SO_HB_RES4_N_OUT)            << 5;  //      
	s_au8_outputData1[1] |=  HWA_GetOutputStatus(SO_HB_RES5_P_OUT)            << 6;  //      
	s_au8_outputData1[1] |=  HWA_GetOutputStatus(SO_HB_RES5_N_OUT)            << 7;  //

    //Byte 2
	s_au8_outputData1[2] |=  HWA_GetOutputStatus(SO_LR_POS_LAMP_OUT)            << 0;  //      
	s_au8_outputData1[2] |=  HWA_GetOutputStatus(SO_RR_POS_LAMP_OUT)            << 1;  //      
	s_au8_outputData1[2] |=  HWA_GetOutputStatus(SO_L_BRAKE_LIGHT_OUT)          << 2;  //      
	s_au8_outputData1[2] |=  HWA_GetOutputStatus(SO_R_BRAKE_LIGHT_OUT)          << 3;  //      
	s_au8_outputData1[2] |=  HWA_GetOutputStatus(SO_L_REVERSE_LIGHT_OUT)        << 4;  //     
	s_au8_outputData1[2] |=  HWA_GetOutputStatus(SO_R_REVERSE_LIGHT_OUT)        << 5;  //      
	s_au8_outputData1[2] |=  HWA_GetOutputStatus(SO_LR_TURN_LIGHT_OUT)          << 6;  //      
	s_au8_outputData1[2] |=  HWA_GetOutputStatus(SO_RR_TURN_LIGHT_OUT)          << 7;  //

    //Byte 3
	s_au8_outputData1[3] |=  HWA_GetOutputStatus(SO_ACCELERATOR_PEDAL_CARPET_LAMP_OUT)       << 0;  //      
	s_au8_outputData1[3] |=  HWA_GetOutputStatus(SO_BRAKE_PEDAL_CARPET_LAMP_OUT)             << 1;  //      
	s_au8_outputData1[3] |=  HWA_GetOutputStatus(SO_TRUNK_LAMP_OUT)             << 2;  //      
	s_au8_outputData1[3] |=  HWA_GetOutputStatus(SO_LICENSE_LAMP_OUT)           << 3;  //      
	s_au8_outputData1[3] |=  HWA_GetOutputStatus(SO_HSD_RESERVED_1_OUT)         << 4;  //     
	s_au8_outputData1[3] |=  HWA_GetOutputStatus(SO_HIGH_BRAKE_LIGHT_OUT)       << 5;  //      
	s_au8_outputData1[3] |=  HWA_GetOutputStatus(SO_TOWBAR_BRAKE_LIGHT_OUT)     << 6;  //      
	s_au8_outputData1[3] |=  HWA_GetOutputStatus(SO_LR_FOG_OUT)                 << 7;  //

    //Byte 4
	s_au8_outputData1[4] |=  HWA_GetOutputStatus(SO_RR_FOG_OUT)                 << 0;  //      
	s_au8_outputData1[4] |=  HWA_GetOutputStatus(SO_TOWBAR_REVERSE_LIGHT_OUT)   << 1;  //      
	s_au8_outputData1[4] |=  HWA_GetOutputStatus(SO_TOWBAR_L_TURN_LIGHT_OUT)    << 2;  //      
	s_au8_outputData1[4] |=  HWA_GetOutputStatus(SO_TOWBAR_L_POS_LAMP_OUT)      << 3;  //      
	s_au8_outputData1[4] |=  HWA_GetOutputStatus(SO_TOWBAR_R_POS_LAMP_OUT)      << 4;  //     
	s_au8_outputData1[4] |=  HWA_GetOutputStatus(SO_TOWBAR_R_TURN_LIGHT_OUT)    << 5;  //      
	s_au8_outputData1[4] |=  HWA_GetOutputStatus(SO_TOWBAR_R_FOG_OUT)           << 6;  //      
//	s_au8_outputData1[4] |=  HWA_GetOutputStatus(SO_SWITCH_DISB_OUT)            << 7;  //

    //Byte 5
	s_au8_outputData1[5] |=  HWA_GetOutputStatus(SO_LR_WIN_AC_OUT)              << 0;  //      
	s_au8_outputData1[5] |=  HWA_GetOutputStatus(SO_RR_WIN_AC_OUT)              << 1;  //      
	s_au8_outputData1[5] |=  HWA_GetOutputStatus(SO_R_WIN_HEAT_RELAY_OUT)       << 2;  //      
	s_au8_outputData1[5] |=  HWA_GetOutputStatus(SO_RL_SEAT_BACKREST_HEAT_OUT)  << 3;  //      
	s_au8_outputData1[5] |=  HWA_GetOutputStatus(SO_LSD_RES1_OUT)               << 4;  //     
	s_au8_outputData1[5] |=  HWA_GetOutputStatus(SO_LSD_RES3_OUT)               << 5;  //      
	s_au8_outputData1[5] |=  HWA_GetOutputStatus(SO_LSD_RES2_OUT)               << 6;  //      
//	s_au8_outputData1[5] |=  HWA_GetOutputStatus(SO_POWER_5V_EN_OUT)            << 7;  //

    //Byte 6
	s_au8_outputData1[6] |=  HWA_GetOutputStatus(SO_H_B_RES2_OUT)               << 0;  //      
	s_au8_outputData1[6] |=  HWA_GetOutputStatus(SO_H_B_RES1_OUT)               << 1;  //      
	s_au8_outputData1[6] |=  ((HWA_GetOutputStatus(SO_RL_SEAT_CUSHION_HEAT_OUT)>0)?1:0)    << 2;  //      
	s_au8_outputData1[6] |=  ((HWA_GetOutputStatus(SO_RM_SEAT_CUSHION_HEAT_OUT)>0)?1:0)    << 3;  //      
	s_au8_outputData1[6] |=  ((HWA_GetOutputStatus(SO_RR_SEAT_BACKREST_HEAT_OUT)>0)?1:0)   << 4;  //     
	s_au8_outputData1[6] |=  ((HWA_GetOutputStatus(SO_RR_SEAT_CUSHION_HEAT_OUT)>0)?1:0)    << 5;  //      
	s_au8_outputData1[6] |=  ((HWA_GetOutputStatus(SO_MCU_PWM_7100_1_OUT)>0)?1:0)          << 6;  //      
//	s_au8_outputData1[6] |=  HWA_GetOutputStatus(SO_UBUB_CHARGER_ON_OUT)        << 7;  //

    //Byte 7
	s_au8_outputData1[7] |=  ((HWA_GetOutputStatus(SO_RL_SEAT_CUSHION_VENT_OUT)>0)?1:0)    << 0;  //      
	s_au8_outputData1[7] |=  ((HWA_GetOutputStatus(SO_RR_SEAT_CUSHION_VENT_OUT)>0)?1:0)    << 1;  //      
	s_au8_outputData1[7] |=  ((HWA_GetOutputStatus(SO_RL_SEAT_BACKREST_VENT_OUT)>0)?1:0)   << 2;  //      
	s_au8_outputData1[7] |=  ((HWA_GetOutputStatus(SO_RR_SEAT_BACKREST_VENT_OUT)>0)?1:0)   << 3;  //      
//	s_au8_outputData1[7] |=  HWA_GetOutputStatus(SO_DRVOFF_LH_OUT)              << 4;  //     
//	s_au8_outputData1[7] |=  HWA_GetOutputStatus(SO_EN_PWR_IOMUX_OUT)           << 5;  //      
//	s_au8_outputData1[7] |=  HWA_GetOutputStatus(SO_SLE_INDICATE_STATE_OUT)     << 6;  //      
//	s_au8_outputData1[7] |=  HWA_GetOutputStatus(SO_UBUB_CHARGER_ON_OUT)        << 7;  //

    s_pduInfo.sdu = s_au8_outputData1;
    s_pduInfo.id = 0x6F3;

    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);

}


void AdcMonitor(void)
{
    UINT8 s_au8_AdcData0[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_AdcData1[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_AdcData2[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_AdcData3[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_AdcData4[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_AdcData5[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_AdcData6[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_AdcData7[8]={0,0,0,0,0,0,0,0}; 
	UINT8 s_au8_AdcData8[8]={0,0,0,0,0,0,0,0}; 
	UINT8 s_au8_AdcData9[8]={0,0,0,0,0,0,0,0}; 
	UINT8 s_au8_AdcDataA[8]={0,0,0,0,0,0,0,0}; 
	UINT8 s_au8_AdcDataB[8]={0,0,0,0,0,0,0,0}; 
	UINT8 s_au8_AdcDataC[8]={0,0,0,0,0,0,0,0}; 
	UINT8 s_au8_AdcDataD[8]={0,0,0,0,0,0,0,0}; 
	UINT8 s_au8_AdcDataE[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_AdcDataF[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_AdcDataG[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_AdcDataH[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_AdcDataI[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_AdcDataJ[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_AdcDataK[8]={0,0,0,0,0,0,0,0}; 
    UINT8 s_au8_AdcDataL[8]={0,0,0,0,0,0,0,0}; 
	UINT8 s_au8_AdcDataM[8]={0,0,0,0,0,0,0,0}; 
	UINT8 s_au8_AdcDataN[8]={0,0,0,0,0,0,0,0}; 

    Can_PduType s_pduInfo;    
    s_pduInfo.length = 8;    
    s_pduInfo.swPduHandle = 0;

    
    s_au8_AdcData0[0] = HWA_GetAnalogMcuData(AIN_R_WIPER_LOW_SPEED_OUT_DIAG_AN);
    s_au8_AdcData0[1] = HWA_GetAnalogMcuData(AIN_DOWN_TRUNK_RESET_1_L_OUT_DIAG_AN);
    s_au8_AdcData0[2] = HWA_GetAnalogMcuData(AIN_VBAT_B_AN);
    s_au8_AdcData0[3] = HWA_GetAnalogMcuData(AIN_R_CHILD_LOCK_LOCK_OUT_DIAG_AN);
    s_au8_AdcData0[4] = HWA_GetAnalogMcuData(AIN_VBAT_B_EN);
    s_au8_AdcData0[5] = HWA_GetAnalogMcuData(AIN_VBAT_VSP2_AN);
    s_au8_AdcData0[6] = HWA_GetAnalogMcuData(AIN_CHARGING_FLAP_LOCK_OUT_DIAG_AN);
    s_au8_AdcData0[7] = HWA_GetAnalogMcuData(AIN_RR_DOOR_LOCK_OUT_DIAG_AN);


    s_pduInfo.sdu = s_au8_AdcData0;
    s_pduInfo.id = 0x6F7;

    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);

    s_au8_AdcData1[0] = HWA_GetAnalogMcuData(AIN_HSD_IS_2);
    s_au8_AdcData1[1] = HWA_GetAnalogMcuData(AIN_HSD_IS_1);
    s_au8_AdcData1[2] = HWA_GetAnalogMcuData(AIN_HSD_IS_4);
    s_au8_AdcData1[3] = HWA_GetAnalogMcuData(AIN_UP_TRUNK_RESET_OUT_DIAG_AN);
    s_au8_AdcData1[4] = HWA_GetAnalogMcuData(AIN_ACCELERATOR_PEDAL_OUT_OUT_DIAG_AN);
    s_au8_AdcData1[5] = HWA_GetAnalogMcuData(AIN_HSD_IS_SYN_3);
    s_au8_AdcData1[6] = HWA_GetAnalogMcuData(AIN_UP_TRUNK_L_POLES_OUT_DIAG_AN);
    s_au8_AdcData1[7] = HWA_GetAnalogMcuData(AIN_RL_HEADREST_OUT_DIAG_AN);

    s_pduInfo.sdu = s_au8_AdcData1;
    s_pduInfo.id = 0x6F8;

    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);

    s_au8_AdcData2[0] = HWA_GetAnalogMcuData(AIN_RR_SEAT_BACKREST_VENT_OUT_DIAG);
    s_au8_AdcData2[1] = HWA_GetAnalogMcuData(AIN_RR_SEAT_CUSHION_VENT_OUT_DIAG);
    s_au8_AdcData2[2] = HWA_GetAnalogMcuData(AIN_RR_SEAT_CUSHION_HEAT_NTC_IN_P);
    s_au8_AdcData2[3] = HWA_GetAnalogMcuData(AIN_RL_SEAT_BACKREST_VENT_OUT_DIAG);
    s_au8_AdcData2[4] = HWA_GetAnalogMcuData(AIN_HSD_IS_5);
    s_au8_AdcData2[5] = HWA_GetAnalogMcuData(AIN_RR_SEAT_CUSHION_HEAT_NTC_IN_N);
    s_au8_AdcData2[6] = HWA_GetAnalogMcuData(AIN_RL_SEAT_CUSHION_VENT_OUT_DIAG);
    s_au8_AdcData2[7] = HWA_GetAnalogMcuData(AIN_HSD_IS_3);

    s_pduInfo.sdu = s_au8_AdcData2;
    s_pduInfo.id = 0x6F9;

    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);

    s_au8_AdcData3[0] = HWA_GetAnalogMcuData(AIN_HSD_IS_SYN_5);
    s_au8_AdcData3[1] = HWA_GetAnalogMcuData(AIN_VBAT_AN);
    s_au8_AdcData3[2] = HWA_GetAnalogMcuData(AIN_LR_DOOR_LOCK_OUT_DIAG_AN);
    s_au8_AdcData3[3] = HWA_GetAnalogMcuData(AIN_VBAT_VSP1_AN);
    s_au8_AdcData3[4] = HWA_GetAnalogMcuData(AIN_IGN_FB_IN);
    s_au8_AdcData3[5] = 0x00;
    s_au8_AdcData3[6] = 0x00;
    s_au8_AdcData3[7] = 0x00;

    s_pduInfo.sdu = s_au8_AdcData3;
    s_pduInfo.id = 0x6FA;

    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);


    s_au8_AdcData4[0] = HWA_GetAnalogMuxData(AN_MUX_1,MUX_CH0);//
	s_au8_AdcData4[1] = HWA_GetAnalogMuxData(AN_MUX_1,MUX_CH1);//
	s_au8_AdcData4[2] = HWA_GetAnalogMuxData(AN_MUX_1,MUX_CH2);//
	s_au8_AdcData4[3] = HWA_GetAnalogMuxData(AN_MUX_1,MUX_CH3);//
	s_au8_AdcData4[4] = HWA_GetAnalogMuxData(AN_MUX_1,MUX_CH4);//
	s_au8_AdcData4[5] = HWA_GetAnalogMuxData(AN_MUX_1,MUX_CH5);//
	s_au8_AdcData4[6] = HWA_GetAnalogMuxData(AN_MUX_1,MUX_CH6);//
	s_au8_AdcData4[7] = HWA_GetAnalogMuxData(AN_MUX_1,MUX_CH7);//

    s_pduInfo.sdu = s_au8_AdcData4;
    s_pduInfo.id = 0x6FB;

    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);


    s_au8_AdcData5[0] = HWA_GetAnalogMuxData(AN_MUX_2,MUX_CH0);//
	s_au8_AdcData5[1] = HWA_GetAnalogMuxData(AN_MUX_2,MUX_CH1);//
	s_au8_AdcData5[2] = HWA_GetAnalogMuxData(AN_MUX_2,MUX_CH2);//
	s_au8_AdcData5[3] = HWA_GetAnalogMuxData(AN_MUX_2,MUX_CH3);//
	s_au8_AdcData5[4] = HWA_GetAnalogMuxData(AN_MUX_2,MUX_CH4);//
	s_au8_AdcData5[5] = HWA_GetAnalogMuxData(AN_MUX_2,MUX_CH5);//
	s_au8_AdcData5[6] = HWA_GetAnalogMuxData(AN_MUX_2,MUX_CH6);//
	s_au8_AdcData5[7] = HWA_GetAnalogMuxData(AN_MUX_2,MUX_CH7);//

    s_pduInfo.sdu = s_au8_AdcData5;
    s_pduInfo.id = 0x6FC;

    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);


//  s_au8_AdcData6[0] = HWA_GetAnalogMuxData(AN_MUX_3,MUX_CH0);
//	s_au8_AdcData6[1] = HWA_GetAnalogMuxData(AN_MUX_3,MUX_CH1);
//	s_au8_AdcData6[2] = HWA_GetAnalogMuxData(AN_MUX_3,MUX_CH2);
	s_au8_AdcData6[3] = HWA_GetAnalogMuxData(AN_MUX_3,MUX_CH3);//
	s_au8_AdcData6[4] = HWA_GetAnalogMuxData(AN_MUX_3,MUX_CH4);//
	s_au8_AdcData6[5] = HWA_GetAnalogMuxData(AN_MUX_3,MUX_CH5);//
	s_au8_AdcData6[6] = HWA_GetAnalogMuxData(AN_MUX_3,MUX_CH6);//
	s_au8_AdcData6[7] = HWA_GetAnalogMuxData(AN_MUX_3,MUX_CH7);//

    s_pduInfo.sdu = s_au8_AdcData6;
    s_pduInfo.id = 0x6FD;

    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);


    s_au8_AdcData7[0] = HWA_GetAnalogMuxData(AN_MUX_4,MUX_CH0);//
	s_au8_AdcData7[1] = HWA_GetAnalogMuxData(AN_MUX_4,MUX_CH1);//
	s_au8_AdcData7[2] = HWA_GetAnalogMuxData(AN_MUX_4,MUX_CH2);//
	s_au8_AdcData7[3] = HWA_GetAnalogMuxData(AN_MUX_4,MUX_CH3);//
	s_au8_AdcData7[4] = HWA_GetAnalogMuxData(AN_MUX_4,MUX_CH4);//
	s_au8_AdcData7[5] = HWA_GetAnalogMuxData(AN_MUX_4,MUX_CH5);//
	s_au8_AdcData7[6] = HWA_GetAnalogMuxData(AN_MUX_4,MUX_CH6);//
	s_au8_AdcData7[7] = HWA_GetAnalogMuxData(AN_MUX_4,MUX_CH7);//

    s_pduInfo.sdu = s_au8_AdcData7;
    s_pduInfo.id = 0x6FE;

    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);


    s_au8_AdcData8[0] = HWA_GetAnalogMuxData(AN_MUX_5,MUX_CH0);//
	s_au8_AdcData8[1] = HWA_GetAnalogMuxData(AN_MUX_5,MUX_CH1);//
	s_au8_AdcData8[2] = HWA_GetAnalogMuxData(AN_MUX_5,MUX_CH2);//
	s_au8_AdcData8[3] = HWA_GetAnalogMuxData(AN_MUX_5,MUX_CH3);//
	s_au8_AdcData8[4] = HWA_GetAnalogMuxData(AN_MUX_5,MUX_CH4);//
	s_au8_AdcData8[5] = HWA_GetAnalogMuxData(AN_MUX_5,MUX_CH5);//
	s_au8_AdcData8[6] = HWA_GetAnalogMuxData(AN_MUX_5,MUX_CH6);//
	s_au8_AdcData8[7] = HWA_GetAnalogMuxData(AN_MUX_5,MUX_CH7);//

    s_pduInfo.sdu = s_au8_AdcData8;
    s_pduInfo.id = 0x6FF;

    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);



//  s_au8_AdcData9[0] = HWA_GetAnalogMuxData(AN_MUX_8,MUX_CH0);//
	s_au8_AdcData9[1] = HWA_GetAnalogMuxData(AN_MUX_8,MUX_CH1);//
//	s_au8_AdcData9[2] = HWA_GetAnalogMuxData(AN_MUX_8,MUX_CH2);//
//	s_au8_AdcData9[3] = HWA_GetAnalogMuxData(AN_MUX_8,MUX_CH3);//
	s_au8_AdcData9[4] = HWA_GetAnalogMuxData(AN_MUX_8,MUX_CH4);//
//	s_au8_AdcData9[5] = HWA_GetAnalogMuxData(AN_MUX_8,MUX_CH5);//
//	s_au8_AdcData9[6] = HWA_GetAnalogMuxData(AN_MUX_8,MUX_CH6);//
//	s_au8_AdcData9[7] = HWA_GetAnalogMuxData(AN_MUX_8,MUX_CH7);//

    s_pduInfo.sdu = s_au8_AdcData9;
    s_pduInfo.id = 0x7F0;

    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);


    s_au8_AdcDataA[0] = HWA_GetAnalogMuxData(AN_MUX_9,MUX_CH0);//
	s_au8_AdcDataA[1] = HWA_GetAnalogMuxData(AN_MUX_9,MUX_CH1);//
	s_au8_AdcDataA[2] = HWA_GetAnalogMuxData(AN_MUX_9,MUX_CH2);//
	s_au8_AdcDataA[3] = HWA_GetAnalogMuxData(AN_MUX_9,MUX_CH3);//
	s_au8_AdcDataA[4] = HWA_GetAnalogMuxData(AN_MUX_9,MUX_CH4);//
	s_au8_AdcDataA[5] = HWA_GetAnalogMuxData(AN_MUX_9,MUX_CH5);//
//	s_au8_AdcDataA[6] = HWA_GetAnalogMuxData(AN_MUX_9,MUX_CH6);//
//	s_au8_AdcDataA[7] = HWA_GetAnalogMuxData(AN_MUX_9,MUX_CH7);//

    s_pduInfo.sdu = s_au8_AdcDataA;
    s_pduInfo.id = 0x7F1;

    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);

    s_au8_AdcDataB[0] = HWA_GetAnalogMuxData(AN_MUX_12,MUX_CH0);//
	s_au8_AdcDataB[1] = HWA_GetAnalogMuxData(AN_MUX_12,MUX_CH1);//
	s_au8_AdcDataB[2] = HWA_GetAnalogMuxData(AN_MUX_12,MUX_CH2);//
	s_au8_AdcDataB[3] = HWA_GetAnalogMuxData(AN_MUX_12,MUX_CH3);//
	s_au8_AdcDataB[4] = HWA_GetAnalogMuxData(AN_MUX_12,MUX_CH4);//
	s_au8_AdcDataB[5] = HWA_GetAnalogMuxData(AN_MUX_12,MUX_CH5);//
	s_au8_AdcDataB[6] = HWA_GetAnalogMuxData(AN_MUX_12,MUX_CH6);//
	s_au8_AdcDataB[7] = HWA_GetAnalogMuxData(AN_MUX_12,MUX_CH7);//

    s_pduInfo.sdu = s_au8_AdcDataB;
    s_pduInfo.id = 0x7F2;

    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);

    s_au8_AdcDataC[0] = HWA_GetAnalogMuxData(AN_MUX_13,MUX_CH0);//
	s_au8_AdcDataC[1] = HWA_GetAnalogMuxData(AN_MUX_13,MUX_CH1);//
	s_au8_AdcDataC[2] = HWA_GetAnalogMuxData(AN_MUX_13,MUX_CH2);//
	s_au8_AdcDataC[3] = HWA_GetAnalogMuxData(AN_MUX_13,MUX_CH3);//
	s_au8_AdcDataC[4] = HWA_GetAnalogMuxData(AN_MUX_13,MUX_CH4);//
	s_au8_AdcDataC[5] = HWA_GetAnalogMuxData(AN_MUX_13,MUX_CH5);//
	s_au8_AdcDataC[6] = HWA_GetAnalogMuxData(AN_MUX_13,MUX_CH6);//
	s_au8_AdcDataC[7] = HWA_GetAnalogMuxData(AN_MUX_13,MUX_CH7);//

    s_pduInfo.sdu = s_au8_AdcDataC;
    s_pduInfo.id = 0x7F3;

    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);

    
}




