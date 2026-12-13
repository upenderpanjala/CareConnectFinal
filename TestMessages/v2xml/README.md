# HL7 v2 XML test files — all message types

Generated from `Samples/HL7/*.hl7`. Each type comes in two client styles:

| File | Style |
|---|---|
| `<TYPE>.xml` | Standard v2 XML: root element named after the message structure, `urn:hl7-org:v2xml` namespace |
| `<TYPE>_noroot.xml` | Segments only, no root element (as some clients send it) |

Drop any of them into a FolderWatch channel's inbound folder, or paste into the
Transformation workbench and click **Run on Channel**. No field mapping is needed:
the engine finds the message header (MSH / MSH.9), converts the XML to pipe HL7 v2
(`Services/Hl7V2XmlConverter.cs`) and processes it like MLLP / `.hl7` input.

Covered types: ADT A01, BAR P01, DFT P03, MFN M02, OML O21, ORM O01, ORU R01, SIU S12.
