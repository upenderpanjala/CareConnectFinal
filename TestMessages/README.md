# CareConnect Test Messages

Use these to verify the auto-fill mapping in Transformation → Input panel.

---

## Test 1 — Epic-style XML (`test1_epic_xml.xml`)
**Tag names match ProPM exactly.**  
Expected: 100% auto-fill. Every row in the mapping table should populate without manual entry.

Patient: Robert Williams, MRN987654, Springfield IL  
Insurance: BCBS (primary) + Aetna (secondary)

---

## Test 2 — Cerner-style XML (`test2_cerner_xml.xml`)
**Uses Cerner tag names** — GivenName, FamilyName, BirthDate, PatientIdentifier, AddressLine1, Municipality, Region, PostCode, AdministrativeSex, EmailAddr, BusinessPhone, AccountNo, SsnNumber, District.  
Expected: alias-matching fills all demographic fields. Verifies the alias table works for Cerner vendors.

Patient: Patricia Johnson, MRN112233, Houston TX  
Insurance: UnitedHealth (primary) + Cigna (secondary)

---

## Test 3 — Generic JSON (`test3_generic_json.json`)
**Uses flat JSON with common short-form keys** — mrn, fname, lname, dob, sex, addr1, city, state, zip, phone, email, ssn, accountno.  
Expected: JSON walker + alias matching fills most fields. Verifies JSON input format works.

Patient: Michael Thompson, MRN556677, Phoenix AZ  
Insurance: Humana (primary) + Kaiser (secondary)

---

## Test 4 — Full HL7 v2 ADT^A08 (`test4_hl7v2_adt_a08.hl7`)
**Standard HL7 v2.5 pipe-delimited message** with segments: MSH, EVN, PID, NK1, PV1, PV2, IN1(x2), IN2(x2), GT1.  
Expected: segment-field mapping (MSH.3, PID.3, PV1.7, etc.) fills header and demographic fields.

Patient: Sandra Davis, MRN998877, Dallas TX  
Insurance: BCBS (primary) + Aetna (secondary)

---

## How to Test

1. Open CareConnect → Transformation
2. Select a channel and ADT A08 message type → mapping table loads
3. Paste the content of a test file into the Input box
4. Click the **▶ Transform (Preview)** button — it appears below the mapping table
5. Verify the "Your XML Path" column is auto-filled before transform runs
