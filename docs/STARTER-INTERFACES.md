# Starter interfaces

Settings for the eight message types CareConnect handles. Create a channel with these, point it at the customer's system, then use the **Setup check** page to confirm the port and destination. Sample messages are in `Samples/HL7`.

| Interface | Typical sender | Message | Source | Suggested output | Sample |
|---|---|---|---|---|---|
| Admit / discharge / transfer | EHR | ADT^A01, A03, A08 | MLLP, one port per sender | FHIR R4 to the receiving system's API | ADT_A01_Admit.hl7 |
| Lab and imaging results | Lab system | ORU^R01 | MLLP | FHIR R4 or JSON | ORU_R01_Results.hl7 |
| Orders | EHR | ORM^O01, OML^O21 | MLLP | JSON or HL7 v2 | ORM_O01_Order.hl7, OML_O21_LabOrder.hl7 |
| Scheduling | Scheduling system | SIU^S12 | MLLP | JSON | SIU_S12_Schedule.hl7 |
| Charges and billing | EHR or PM system | DFT^P03, BAR^P01 | MLLP or SFTP folder | SQL into the billing database | DFT_P03_Charge.hl7, BAR_P01_Billing.hl7 |
| Staff directory | HR / credentialing | MFN^M02 | MLLP or SFTP folder | SQL | MFN_M02_Staff.hl7 |

## Rules that apply to every interface
- One MLLP port per sending system. Set the allowed sending application and facility so other senders are rejected.
- Turn on TLS for any sender that is not on the same network.
- Leave "send SSN" off unless the receiver needs it and the customer approves.
- If the receiver wants specific field names or formats, save mappings in the Transformation designer. They apply to JSON and FHIR R4 output.
- Before go-live: run **Setup check**, send each sample once, and confirm the receiver got the expected fields.
