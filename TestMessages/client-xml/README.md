# Client XML / JSON in the client's own layout — all message types

Each file uses node names a real client might send (Epic-, Cerner-, lab- and billing-style,
namespaced, flat, JSON), **not** ProPM names. Use them to test the mapping workflow:

1. Transformation → pick the channel and the message type (ADT, SIU, MFN, DFT, ORU, BAR, ORM, OML).
2. Paste the file into **Input** and click **Map** — "Your XML Path" fills from the server.
3. Check the paths, click **Save Mappings** (blank rows are optional and are not saved).
4. Drop the same file into the channel's inbound folder: the engine applies the saved
   mappings to every inbound file (folder, MLLP, HTTP, SFTP), not only in the workbench.

| File | Type | Shows |
|---|---|---|
| `ADT_custom.xml` | ADT A08 | Epic-style, namespace prefix, 2 coverages → IN1 ×2, guarantor |
| `ADT_cerner_style.xml` | ADT A04 | Cerner-style names, attending physician → PV1-7, event A04 |
| `BAR_custom.xml` | BAR P01 | encounter → PV1, policy → IN1, responsible party → guarantor |
| `DFT_custom.xml` | DFT P03 | 2 charges → FT1 ×2 |
| `SIU_custom.xml` | SIU S12 | appointment, doctor → AIP, location → AIL / PV1 |
| `SIU_flat.xml` | SIU S14 | flat `patient_last_name` style, no provider (AIP stays empty) |
| `MFN_custom.xml` | MFN M02 | practitioner master → STF / PRA |
| `ORU_custom.xml` | ORU R01 | default namespace, 3 results → OBX ×3 |
| `ORU_custom.json` | ORU R01 | JSON client, results array |
| `OML_custom.xml` | OML O21 | requisition, ordering provider, specimen → SPM |
| `ORM_custom.xml` | ORM O01 | order request → ORC / OBR |

If a client's XML has no message-type node, the type selected in the workbench is saved with
the mappings (as `=SIU` / `=S12` constant rows), so inbound files from that client still route.
