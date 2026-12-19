using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace CareConnect.Services
{
    /// <summary>
    /// HL7 v2.5.1 names for every segment field and component, so output carries "PID" -> "patientName" -> "familyName"
    /// instead of position numbers. Anything the dictionary does not know is still written, named field{n} / component{n},
    /// so no value is ever dropped. Also works the other way (names back to positions) for JSON as input.
    /// </summary>
    public static class Hl7Names
    {
        // Segment -> comma separated "fieldName[:DataType]" in field order.
        private static readonly Dictionary<string, string[]> Segs = new(StringComparer.OrdinalIgnoreCase)
        {
            ["MSH"] = "fieldSeparator,encodingCharacters,sendingApplication:HD,sendingFacility:HD,receivingApplication:HD,receivingFacility:HD,messageDateTime,security,messageType:MSG,messageControlId,processingId:PT,versionId:VID,sequenceNumber,continuationPointer,acceptAcknowledgmentType,applicationAcknowledgmentType,countryCode,characterSet,principalLanguageOfMessage:CE,alternateCharacterSetHandlingScheme,messageProfileIdentifier:EI".Split(','),
            ["EVN"] = "eventTypeCode,recordedDateTime,dateTimePlannedEvent,eventReasonCode:CE,operatorId:XCN,eventOccurred,eventFacility:HD".Split(','),
            ["PID"] = "setId,patientId:CX,patientIdentifierList:CX,alternatePatientId:CX,patientName:XPN,mothersMaidenName:XPN,dateOfBirth,administrativeSex,patientAlias:XPN,race:CE,patientAddress:XAD,countyCode,phoneNumberHome:XTN,phoneNumberBusiness:XTN,primaryLanguage:CE,maritalStatus:CE,religion:CE,patientAccountNumber:CX,ssnNumber,driversLicenseNumber,mothersIdentifier:CX,ethnicGroup:CE,birthPlace,multipleBirthIndicator,birthOrder,citizenship:CE,veteransMilitaryStatus:CE,nationality:CE,patientDeathDateAndTime,patientDeathIndicator,identityUnknownIndicator,identityReliabilityCode,lastUpdateDateTime,lastUpdateFacility:HD,speciesCode:CE,breedCode:CE,strain,productionClassCode:CE,tribalCitizenship:CE".Split(','),
            ["PD1"] = "livingDependency,livingArrangement,patientPrimaryFacility:XON,patientPrimaryCareProvider:XCN,studentIndicator,handicap,livingWillCode,organDonorCode,separateBill,duplicatePatient:CX,publicityCode:CE,protectionIndicator".Split(','),
            ["NK1"] = "setId,name:XPN,relationship:CE,address:XAD,phoneNumber:XTN,businessPhoneNumber:XTN,contactRole:CE,startDate,endDate,jobTitle,jobCodeClass,employeeNumber,organizationName:XON,maritalStatus:CE,administrativeSex,dateOfBirth,livingDependency,ambulatoryStatus,citizenship:CE,primaryLanguage:CE,livingArrangement,publicityCode:CE,protectionIndicator,studentIndicator,religion:CE,mothersMaidenName:XPN,nationality:CE,ethnicGroup:CE,contactReason:CE,contactPersonName:XPN,contactPersonTelephone:XTN,contactPersonAddress:XAD,nextOfKinIdentifiers:CX,jobStatus,race:CE,handicap,contactPersonSocialSecurityNumber".Split(','),
            ["PV1"] = "setId,patientClass,assignedPatientLocation:PL,admissionType,preadmitNumber:CX,priorPatientLocation:PL,attendingDoctor:XCN,referringDoctor:XCN,consultingDoctor:XCN,hospitalService,temporaryLocation:PL,preadmitTestIndicator,readmissionIndicator,admitSource,ambulatoryStatus,vipIndicator,admittingDoctor:XCN,patientType,visitNumber:CX,financialClass,chargePriceIndicator,courtesyCode,creditRating,contractCode,contractEffectiveDate,contractAmount,contractPeriod,interestCode,transferToBadDebtCode,transferToBadDebtDate,badDebtAgencyCode,badDebtTransferAmount,badDebtRecoveryAmount,deleteAccountIndicator,deleteAccountDate,dischargeDisposition,dischargedToLocation,dietType:CE,servicingFacility,bedStatus,accountStatus,pendingLocation:PL,priorTemporaryLocation:PL,admitDateTime,dischargeDateTime,currentPatientBalance,totalCharges,totalAdjustments,totalPayments,alternateVisitId:CX,visitIndicator,otherHealthcareProvider:XCN".Split(','),
            ["PV2"] = "priorPendingLocation:PL,accommodationCode:CE,admitReason:CE,transferReason:CE,patientValuables,patientValuablesLocation,visitUserCode,expectedAdmitDateTime,expectedDischargeDateTime,estimatedLengthOfInpatientStay,actualLengthOfInpatientStay,visitDescription,referralSourceCode:XCN,previousServiceDate,employmentIllnessRelatedIndicator,purgeStatusCode,purgeStatusDate,specialProgramCode,retentionIndicator,expectedNumberOfInsurancePlans,visitPublicityCode,visitProtectionIndicator,clinicOrganizationName:XON,patientStatusCode,visitPriorityCode,previousTreatmentDate,expectedDischargeDisposition,signatureOnFileDate,firstSimilarIllnessDate,patientChargeAdjustmentCode:CE,recurringServiceCode,billingMediaCode,expectedSurgeryDateTime,militaryPartnershipCode,militaryNonAvailabilityCode,newbornBabyIndicator,babyDetainedIndicator".Split(','),
            ["DG1"] = "setId,diagnosisCodingMethod,diagnosisCode:CE,diagnosisDescription,diagnosisDateTime,diagnosisType,majorDiagnosticCategory:CE,diagnosticRelatedGroup:CE,drgApprovalIndicator,drgGrouperReviewCode,outlierType:CE,outlierDays,outlierCost,grouperVersionAndType,diagnosisPriority,diagnosingClinician:XCN,diagnosisClassification,confidentialIndicator,attestationDateTime,diagnosisIdentifier:EI,diagnosisActionCode".Split(','),
            ["IN1"] = "setId,insurancePlanId:CE,insuranceCompanyId:CX,insuranceCompanyName:XON,insuranceCompanyAddress:XAD,insuranceCompanyContactPerson:XPN,insuranceCompanyPhoneNumber:XTN,groupNumber,groupName:XON,insuredsGroupEmployerId:CX,insuredsGroupEmployerName:XON,planEffectiveDate,planExpirationDate,authorizationInformation,planType,nameOfInsured:XPN,insuredsRelationshipToPatient:CE,insuredsDateOfBirth,insuredsAddress:XAD,assignmentOfBenefits,coordinationOfBenefits,coordinationOfBenefitsPriority,noticeOfAdmissionFlag,noticeOfAdmissionDate,reportOfEligibilityFlag,reportOfEligibilityDate,releaseInformationCode,preAdmitCertification,verificationDateTime,verificationBy:XCN,typeOfAgreementCode,billingStatus,lifetimeReserveDays,delayBeforeLifetimeReserveDay,companyPlanCode,policyNumber,policyDeductible,policyLimitAmount,policyLimitDays,roomRateSemiPrivate,roomRatePrivate,insuredsEmploymentStatus:CE,insuredsAdministrativeSex,insuredsEmployersAddress:XAD,verificationStatus,priorInsurancePlanId,coverageType,handicap,insuredsIdNumber:CX,signatureCode,signatureCodeDate,insuredsBirthPlace,vipIndicator".Split(','),
            ["GT1"] = "setId,guarantorNumber:CX,guarantorName:XPN,guarantorSpouseName:XPN,guarantorAddress:XAD,guarantorPhoneHome:XTN,guarantorPhoneBusiness:XTN,guarantorDateOfBirth,guarantorAdministrativeSex,guarantorType,guarantorRelationship:CE,guarantorSsn,guarantorDateBegin,guarantorDateEnd,guarantorPriority,guarantorEmployerName:XPN,guarantorEmployerAddress:XAD,guarantorEmployerPhone:XTN,guarantorEmployeeIdNumber:CX,guarantorEmploymentStatus,guarantorOrganizationName:XON".Split(','),
            ["AL1"] = "setId,allergenTypeCode:CE,allergenCode:CE,allergySeverityCode:CE,allergyReactionCode,identificationDate".Split(','),
            ["ORC"] = "orderControl,placerOrderNumber:EI,fillerOrderNumber:EI,placerGroupNumber:EI,orderStatus,responseFlag,quantityTiming:TQ,parentOrder,dateTimeOfOrderEvent,enteredBy:XCN,verifiedBy:XCN,orderingProvider:XCN,enterersLocation:PL,callBackPhoneNumber:XTN,orderEffectiveDateTime,orderControlCodeReason:CE,enteringOrganization:CE,enteringDevice:CE,actionBy:XCN,advancedBeneficiaryNoticeCode:CE,orderingFacilityName:XON,orderingFacilityAddress:XAD,orderingFacilityPhoneNumber:XTN,orderingProviderAddress:XAD".Split(','),
            ["OBR"] = "setId,placerOrderNumber:EI,fillerOrderNumber:EI,universalServiceIdentifier:CE,priority,requestedDateTime,observationDateTime,observationEndDateTime,collectionVolume:CQ,collectorIdentifier:XCN,specimenActionCode,dangerCode:CE,relevantClinicalInformation,specimenReceivedDateTime,specimenSource,orderingProvider:XCN,orderCallbackPhoneNumber:XTN,placerField1,placerField2,fillerField1,fillerField2,resultsReportStatusChangeDateTime,chargeToPractice,diagnosticServiceSectionId,resultStatus,parentResult,quantityTiming:TQ,resultCopiesTo:XCN,parent,transportationMode,reasonForStudy:CE,principalResultInterpreter,assistantResultInterpreter,technician,transcriptionist,scheduledDateTime".Split(','),
            ["OBX"] = "setId,valueType,observationIdentifier:CE,observationSubId,observationValue,units:CE,referenceRange,abnormalFlags:CE,probability,natureOfAbnormalTest,observationResultStatus,effectiveDateOfReferenceRange,userDefinedAccessChecks,dateTimeOfObservation,producersId:CE,responsibleObserver:XCN,observationMethod:CE,equipmentInstanceIdentifier:EI,dateTimeOfAnalysis".Split(','),
            ["NTE"] = "setId,sourceOfComment,comment,commentType:CE".Split(','),
            ["FT1"] = "setId,transactionId,transactionBatchId,transactionDate,transactionPostingDate,transactionType,transactionCode:CE,transactionDescription,transactionDescriptionAlt,transactionQuantity,transactionAmountExtended:CP,transactionAmountUnit:CP,departmentCode:CE,insurancePlanId:CE,insuranceAmount:CP,assignedPatientLocation:PL,feeSchedule,patientType,diagnosisCode:CE,performedByCode:XCN,orderedByCode:XCN,unitCost:CP,fillerOrderNumber:EI,enteredByCode:XCN,procedureCode:CE,procedureCodeModifier:CE".Split(','),
            ["SCH"] = "placerAppointmentId:EI,fillerAppointmentId:EI,occurrenceNumber,placerGroupNumber:EI,scheduleId:CE,eventReason:CE,appointmentReason:CE,appointmentType:CE,appointmentDuration,appointmentDurationUnits:CE,appointmentTimingQuantity:TQ,placerContactPerson:XCN,placerContactPhoneNumber:XTN,placerContactAddress:XAD,placerContactLocation:PL,fillerContactPerson:XCN,fillerContactPhoneNumber:XTN,fillerContactAddress:XAD,fillerContactLocation:PL,enteredByPerson:XCN,enteredByPhoneNumber:XTN,enteredByLocation:PL,parentPlacerAppointmentId:EI,parentFillerAppointmentId:EI,fillerStatusCode:CE,placerOrderNumber:EI,fillerOrderNumber:EI".Split(','),
            ["TQ1"] = "setId,quantity:CQ,repeatPattern,explicitTime,relativeTimeAndUnits:CQ,serviceDuration:CQ,startDateTime,endDateTime,priority,conditionText,textInstruction,conjunction,occurrenceDuration:CQ,totalOccurrences".Split(','),
            ["RGS"] = "setId,segmentActionCode,resourceGroupId:CE".Split(','),
            ["AIS"] = "setId,segmentActionCode,universalServiceIdentifier:CE,startDateTime,startDateTimeOffset,startDateTimeOffsetUnits:CE,duration,durationUnits:CE,allowSubstitutionCode,fillerStatusCode:CE".Split(','),
            ["AIG"] = "setId,segmentActionCode,resourceId:CE,resourceType:CE,resourceGroup:CE,resourceQuantity,resourceQuantityUnits:CE,startDateTime,startDateTimeOffset,startDateTimeOffsetUnits:CE,duration,durationUnits:CE,allowSubstitutionCode,fillerStatusCode:CE".Split(','),
            ["AIL"] = "setId,segmentActionCode,locationResourceId:PL,locationType:CE,locationGroup:CE,startDateTime,startDateTimeOffset,startDateTimeOffsetUnits:CE,duration,durationUnits:CE,allowSubstitutionCode,fillerStatusCode:CE".Split(','),
            ["AIP"] = "setId,segmentActionCode,personnelResourceId:XCN,resourceType:CE,resourceGroup:CE,startDateTime,startDateTimeOffset,startDateTimeOffsetUnits:CE,duration,durationUnits:CE,allowSubstitutionCode,fillerStatusCode:CE".Split(','),
            ["MFI"] = "masterFileIdentifier:CE,masterFileApplicationIdentifier:HD,fileLevelEventCode,enteredDateTime,effectiveDateTime,responseLevelCode".Split(','),
            ["MFE"] = "recordLevelEventCode,mfnControlId,effectiveDateTime,primaryKeyValue:CE,primaryKeyValueType".Split(','),
            ["STF"] = "primaryKeyValue:CE,staffIdentifierList:CX,staffName:XPN,staffType,administrativeSex,dateTimeOfBirth,activeInactiveFlag,department:CE,hospitalService:CE,phone:XTN,officeHomeAddress:XAD,institutionActivationDate,institutionInactivationDate,backupPersonId:CE,emailAddress,preferredMethodOfContact:CE,maritalStatus:CE,jobTitle,jobCodeClass,employmentStatusCode:CE,additionalInsuredOnAuto,driversLicenseNumber,copyAutoInsurance,autoInsuranceExpires,dateLastDmvReview,dateNextDmvReview,race:CE,ethnicGroup:CE,reActivationApprovalIndicator,citizenship:CE,deathDateAndTime,deathIndicator,institutionRelationshipTypeCode:CE,institutionRelationshipPeriod,expectedReturnDate,costCenterCode:CE,generic ClassificationIndicator,inactiveReasonCode:CE".Replace("generic ClassificationIndicator", "genericClassificationIndicator").Split(','),
            ["PRA"] = "primaryKeyValue:CE,practiceGroup:CE,practitionerCategory,providerBilling,specialty,practitionerIdNumbers,privileges,dateEnteredPractice,institution:CE,dateLeftPractice,governmentReimbursementBillingEligibility:CE,setId".Split(','),
            ["ORG"] = "setId,organizationUnitCode:CE,organizationUnitTypeCode:CE,primaryOrgUnitIndicator,practitionerOrgUnitIdentifier:CX,healthCareProviderTypeCode:CE,healthCareProviderClassificationCode:CE,healthCareProviderAreaOfSpecializationCode:CE,effectiveDateRange,employmentStatusCode:CE,boardApprovalIndicator,primaryCarePhysicianIndicator".Split(','),
            ["BLG"] = "whenToCharge,chargeType,accountId:CX,chargeTypeReason:CE".Split(','),
            ["PR1"] = "setId,procedureCodingMethod,procedureCode:CE,procedureDescription,procedureDateTime,procedureFunctionalType,procedureMinutes,anesthesiologist:XCN,anesthesiaCode,anesthesiaMinutes,surgeon:XCN".Split(','),
            ["ROL"] = "roleInstanceId:EI,actionCode,role:CE,rolePerson:XCN,roleBeginDateTime,roleEndDateTime,roleDuration:CE,roleActionReason:CE".Split(','),
            ["LAN"] = "setId,languageCode:CE,languageAbilityCode:CE,languageProficiencyCode:CE".Split(','),
            ["SPM"] = "setId,specimenId:EIP,specimenParentIds:EIP,specimenType:CE,specimenTypeModifier:CE,specimenAdditives:CE,specimenCollectionMethod:CE,specimenSourceSite:CE,specimenSourceSiteModifier:CE,specimenCollectionSite:CE,specimenRole:CE,specimenCollectionAmount:CQ,groupedSpecimenCount,specimenDescription,specimenHandlingCode:CE,specimenRiskCode:CE,specimenCollectionDateTime,specimenReceivedDateTime,specimenExpirationDateTime,specimenAvailability,specimenRejectReason:CE,specimenQuality:CE,specimenAppropriateness:CE,specimenCondition:CE,specimenCurrentQuantity:CQ,numberOfSpecimenContainers,containerType:CE,containerCondition:CE,specimenChildRole:CE".Split(','),
            ["MSA"] = "acknowledgmentCode,messageControlId,textMessage,expectedSequenceNumber,delayedAcknowledgmentType,errorCondition:CE".Split(','),
        };

        // Data type -> component names.
        private static readonly Dictionary<string, string[]> Types = new(StringComparer.OrdinalIgnoreCase)
        {
            ["XPN"] = "familyName,givenName,secondName,suffix,prefix,degree,nameTypeCode,nameRepresentationCode,nameContext,nameValidityRange,nameAssemblyOrder".Split(','),
            ["XAD"] = "streetAddress,otherDesignation,city,stateOrProvince,zipOrPostalCode,country,addressType,otherGeographicDesignation,countyParishCode,censusTract,addressRepresentationCode,addressValidityRange".Split(','),
            ["XTN"] = "telephoneNumber,telecommunicationUseCode,telecommunicationEquipmentType,emailAddress,countryCode,areaCityCode,localNumber,extension,anyText".Split(','),
            ["XCN"] = "idNumber,familyName,givenName,secondName,suffix,prefix,degree,sourceTable,assigningAuthority,nameTypeCode,checkDigit,checkDigitScheme,identifierTypeCode,assigningFacility".Split(','),
            ["XON"] = "organizationName,organizationNameTypeCode,idNumber,checkDigit,checkDigitScheme,assigningAuthority,identifierTypeCode,assigningFacility,nameRepresentationCode,organizationIdentifier".Split(','),
            ["CX"] = "idNumber,checkDigit,checkDigitScheme,assigningAuthority,identifierTypeCode,assigningFacility,effectiveDate,expirationDate".Split(','),
            ["CE"] = "identifier,text,nameOfCodingSystem,alternateIdentifier,alternateText,nameOfAlternateCodingSystem".Split(','),
            ["PL"] = "pointOfCare,room,bed,facility,locationStatus,personLocationType,building,floor,locationDescription".Split(','),
            ["EIP"] = "placerAssignedIdentifier,fillerAssignedIdentifier".Split(','),
            ["EI"] = "entityIdentifier,namespaceId,universalId,universalIdType".Split(','),
            ["HD"] = "namespaceId,universalId,universalIdType".Split(','),
            ["MSG"] = "messageCode,triggerEvent,messageStructure".Split(','),
            ["PT"] = "processingId,processingMode".Split(','),
            ["VID"] = "versionId,internationalizationCode,internationalVersionId".Split(','),
            ["CQ"] = "quantity,units".Split(','),
            ["CP"] = "price,priceType,fromValue,toValue,rangeUnits,rangeType".Split(','),
            ["TQ"] = "quantity,interval,duration,startDateTime,endDateTime,priority,condition,text,conjunction,orderSequencing".Split(','),
        };

        private static (string name, string? type) FieldSpec(string seg, int n)
        {
            if (Segs.TryGetValue(seg, out var a) && n >= 1 && n <= a.Length)
            {
                var s = a[n - 1]; var i = s.IndexOf(':');
                return i < 0 ? (s, null) : (s[..i], s[(i + 1)..]);
            }
            return ($"field{n}", null);
        }

        private static string CompName(string? type, int m) =>
            type != null && Types.TryGetValue(type, out var c) && m >= 1 && m <= c.Length ? c[m - 1] : $"component{m}";

        private static int LastNum(string name) { var i = name.LastIndexOf('.'); return i >= 0 && int.TryParse(name[(i + 1)..], out var k) ? k : 0; }
        private static bool IsRep(XElement e) { var n = e.Name.LocalName; var i = n.LastIndexOf(".rep", StringComparison.Ordinal); return i >= 0; }

        // One component (or sub-component group) -> string or object of sub-components.
        private static JsonNode? Comp(XElement c)
        {
            if (!c.HasElements)
            {
                var t = c.Value.Trim();
                if (t.Length == 0) return null;
                if (t.Contains('&')) return SubSplit(t);
                return t;
            }
            var o = new JsonObject();
            int auto = 0;
            foreach (var s in c.Elements())
            {
                var k = LastNum(s.Name.LocalName); if (k == 0) k = ++auto; else auto = k;
                var v = Comp(s);
                if (v != null) o[$"subComponent{k}"] = v;
            }
            return o.Count == 0 ? null : o;
        }

        private static JsonNode SubSplit(string t)
        {
            var o = new JsonObject(); int k = 0;
            foreach (var p in t.Split('&')) { k++; if (p.Trim().Length > 0) o[$"subComponent{k}"] = p.Trim(); }
            return o;
        }

        private static JsonNode? Rep(IEnumerable<XElement> comps, string? type)
        {
            var o = new JsonObject(); int auto = 0; JsonNode? only1 = null; int count = 0;
            foreach (var c in comps)
            {
                var m = LastNum(c.Name.LocalName); if (m == 0) m = ++auto; else auto = m;
                var v = Comp(c);
                if (v == null) continue;
                count++; if (m == 1) only1 = v.DeepClone();
                o[CompName(type, m)] = v;
            }
            if (o.Count == 0) return null;
            if (type == null && count == 1 && only1 != null) return only1;   // plain field: a bare value, not {component1: ...}
            return o;
        }

        private static JsonNode? TextRep(string t, string? type)
        {
            var o = new JsonObject(); int m = 0; int count = 0; JsonNode? only1 = null;
            foreach (var p in t.Split('^'))
            {
                m++; var v = p.Trim(); if (v.Length == 0) continue;
                count++; JsonNode n = v.Contains('&') ? SubSplit(v) : v;
                if (m == 1) only1 = n.DeepClone();
                o[CompName(type, m)] = n;
            }
            if (o.Count == 0) return null;
            if (type == null && count == 1 && only1 != null) return only1;
            return o;
        }

        private static JsonNode? Field(XElement f, string? type, bool literal)
        {
            if (!f.HasElements)
            {
                var t = f.Value.Trim();
                if (t.Length == 0) return null;
                if (literal) return t;
                var reps = t.Split('~').Select(r => TextRep(r, type)).Where(x => x != null).ToList();
                if (reps.Count == 0) return null;
                if (reps.Count == 1) return reps[0];
                var arr = new JsonArray(); foreach (var r in reps) arr.Add(r); return arr;
            }
            var kids = f.Elements().ToList();
            if (kids.Any(IsRep))
            {
                var list = kids.Select(r => Rep(r.Elements(), type)).Where(x => x != null).ToList();
                if (list.Count == 0) return null;
                if (list.Count == 1) return list[0];
                var arr = new JsonArray(); foreach (var r in list) arr.Add(r); return arr;
            }
            return Rep(kids, type);   // components directly under the field
        }

        // ── senders that put a value one or two places away from the HL7 standard position ──
        // The value is named for what it IS (judged from its shape), the position it came from is kept so nothing moves on the way back.
        private static string RawText(XElement f)
        {
            if (!f.HasElements) return f.Value.Trim();
            var first = f.Elements().Any(IsRep) ? f.Elements().First(IsRep) : f;
            return string.Join("^", first.Elements().Select(c => c.HasElements ? string.Join("&", c.Elements().Select(x => x.Value.Trim())) : c.Value.Trim()));
        }
        private static int Comps(string r) => r.Length == 0 ? 0 : r.Split('^').Count(x => x.Length > 0);
        private static bool Digits(string r) => r.Length > 0 && r.All(char.IsDigit);
        private static bool PersonLike(string r) { var c = r.Split('^'); return c.Length >= 4 && c[1].Length > 0 && c[2].Length > 0 && !Digits(c[0]) || (c.Length >= 3 && c[1].Length > 0 && c[2].Length > 0 && c[0].Length > 0 && !Digits(c[1])); }
        private static bool TimingLike(string r) => System.Text.RegularExpressions.Regex.IsMatch(r, @"^\^\^\^\d{8,14}\^\^");

        private static readonly (string seg, int pos, Func<string, bool> fits, string name, string? type)[] Realign =
        {
            ("PV1", 15, r => PersonLike(r), "admittingDoctor", "XCN"),
            ("PV1", 17, r => r.Contains('^') && Comps(r) == 2, "financialClass", "CE"),
            ("IN1", 18, r => r.Contains('^') && !Digits(r.Split('^')[0]), "nameOfInsured", "XPN"),
            ("IN1", 19, r => r.Length > 0 && r.Length <= 12 && !r.Contains('^') && r.All(char.IsLetter), "insuredsRelationshipToPatient", "CE"),
            ("IN1", 13, r => Digits(r) && r.Length == 8, "planEffectiveDate", null),
            ("IN1", 14, r => Digits(r) && r.Length == 8, "planExpirationDate", null),
            ("PV1", 42, r => Digits(r) && r.Length >= 12, "admitDateTime", null),
            ("IN1", 39, r => r.Length > 0 && !Digits(r), "memberId", null),
            ("IN1", 50, r => r == "Y" || r == "N", "primaryInsuranceFlag", null),
            ("ORC", 6, r => TimingLike(r), "quantityTiming", "TQ"),
            ("OBR", 26, r => TimingLike(r), "quantityTiming", "TQ"),
            ("OBR", 15, r => PersonLike(r), "orderingProvider", "XCN"),
            ("FT1", 14, r => PersonLike(r), "performedByCode", "XCN"),
            ("FT1", 15, r => r.Length > 0 && !r.Contains('^') && r.All(char.IsLetter), "departmentCode", null),
            ("FT1", 18, r => r.Length >= 5 && !r.Contains('^'), "procedureCode", null),
            ("FT1", 20, r => r.Length > 0 && !r.Contains('^') && !Digits(r), "insurancePlanId", null),
            ("PR1", 10, r => PersonLike(r), "surgeon", "XCN"),
            ("MFE", 6, r => r.Length > 0 && r.Length <= 5 && !r.Contains('^') && r.All(char.IsLetter), "primaryKeyValueType", null),
            ("SPM", 10, r => Digits(r) && r.Length >= 8, "specimenCollectionDateTime", null),
            ("SPM", 11, r => Digits(r) && r.Length >= 8, "specimenReceivedDateTime", null),
        };

        /// <summary>The whole message as an ordered list of segments, each with named fields.</summary>
        public static JsonArray Build(XElement? sourceMessage)
        {
            var arr = new JsonArray();
            if (sourceMessage == null) return arr;
            foreach (var seg in sourceMessage.Elements())
            {
                var sn = seg.Name.LocalName;
                var fields = new JsonObject(); int auto = 0; var realigned = new Dictionary<string, int>();
                foreach (var f in seg.Elements())
                {
                    var n = LastNum(f.Name.LocalName); if (n == 0) n = ++auto; else auto = n;
                    var (name, type) = FieldSpec(sn, n);
                    bool literal = sn == "MSH" && n <= 2;
                    var raw = literal ? "" : RawText(f);
                    foreach (var r in Realign)
                        if (r.seg == sn && r.pos == n && raw.Length > 0 && r.fits(raw))
                        { name = r.name; type = r.type; realigned[name] = n; break; }
                    var v = Field(f, type, literal);
                    if (v == null) continue;
                    var key = name; int dup = 2;
                    while (fields.ContainsKey(key)) key = name + dup++;
                    fields[key] = v;
                }
                var entry = new JsonObject { ["segment"] = sn, ["fields"] = fields };
                if (realigned.Count > 0) { var ro = new JsonObject(); foreach (var kv in realigned) ro[kv.Key] = kv.Value; entry["positions"] = ro; }
                arr.Add(entry);
            }
            return arr;
        }



        /// <summary>The message as clean XML: header, then every segment in message order, fields as elements named by HL7 name.</summary>
        public static string ToXml(JsonArray named, DateTime generatedAtUtc)
        {
            static string San(string n) { var s = new string(n.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray()); return s.Length == 0 || char.IsDigit(s[0]) ? "f" + s : s; }
            static void Fill(XElement parent, string name, JsonNode? v)
            {
                if (v is JsonArray a) { foreach (var x in a) Fill(parent, name, x); return; }
                if (v is JsonObject o) { var el = new XElement(San(name)); foreach (var kv in o) Fill(el, kv.Key, kv.Value); if (el.HasElements) parent.Add(el); return; }
                var s = v?.ToString() ?? ""; if (s.Length > 0) parent.Add(new XElement(San(name), s));
            }
            string G(params string[] path)
            {
                JsonNode? n = (named.FirstOrDefault() as JsonObject)?["fields"];
                foreach (var k in path) n = (n as JsonObject)?[k];
                return n?.ToString() ?? "";
            }
            var root = new XElement("Message",
                new XElement("messageType", G("messageType", "messageCode")), new XElement("subType", G("messageType", "triggerEvent")),
                new XElement("facility", G("sendingFacility", "namespaceId")), new XElement("controlId", G("messageControlId")),
                new XElement("generatedAt", generatedAtUtc.ToString("o")));
            var segs = new XElement("segments");
            foreach (var e in named.OfType<JsonObject>())
            {
                var el = new XElement(San((string?)e["segment"] ?? "Segment"));
                if (e["fields"] is JsonObject f) foreach (var kv in f) Fill(el, kv.Key, kv.Value);
                if (el.HasElements) segs.Add(el);
            }
            root.Add(segs);
            return new XDocument(new XDeclaration("1.0", "utf-8", null), root).ToString();
        }

        // ── keyed layout: { "segmentOrder": ["MSH","PID",...], "segments": { "MSH": {...}, "PID": {...}, "IN1": [ {...}, {...} ] } } ──
        // Segments that can repeat are always a list (even with one entry) so a reader never has to guess the type.
        private static readonly HashSet<string> Repeating = new(StringComparer.OrdinalIgnoreCase)
            { "IN1", "IN2", "DG1", "OBX", "OBR", "ORC", "NTE", "FT1", "AL1", "NK1", "GT1", "PR1", "SPM", "AIS", "AIG", "AIL", "AIP", "RGS", "TQ1", "MFE", "ROL", "LAN", "EDU", "CER", "STF", "PRA", "ORG", "PD1", "SCH" };

        public static (JsonObject segments, JsonArray order) ToKeyed(JsonArray list)
        {
            var segs = new JsonObject(); var order = new JsonArray();
            foreach (var e in list.OfType<JsonObject>())
            {
                var name = (string?)e["segment"] ?? ""; if (name.Length == 0) continue;
                order.Add(name);
                var obj = (e["fields"] as JsonObject)?.DeepClone() as JsonObject ?? new JsonObject();
                if (e["positions"] is JsonObject pos) obj["_positions"] = pos.DeepClone();
                if (segs[name] is JsonArray arr) arr.Add(obj);
                else if (segs[name] is JsonObject first) { var a = new JsonArray(); segs.Remove(name); a.Add(first); a.Add(obj); segs[name] = a; }
                else if (Repeating.Contains(name)) segs[name] = new JsonArray(obj);
                else segs[name] = obj;
            }
            return (segs, order);
        }

        public static JsonArray FromKeyed(JsonObject segments, JsonArray order)
        {
            var list = new JsonArray(); var used = new Dictionary<string, int>();
            foreach (var n in order)
            {
                var name = n?.ToString() ?? ""; var node = segments[name]; if (node == null) continue;
                used.TryGetValue(name, out var i); used[name] = i + 1;
                var item = node is JsonArray a ? (i < a.Count ? a[i] as JsonObject : null) : (i == 0 ? node as JsonObject : null);
                if (item == null) continue;
                var fields = (JsonObject)item.DeepClone(); var pos = fields["_positions"]; fields.Remove("_positions");
                var entry = new JsonObject { ["segment"] = name, ["fields"] = fields };
                if (pos != null) entry["positions"] = pos.DeepClone();
                list.Add(entry);
            }
            return list;
        }

        // ── names back to positions (JSON as input) ──
        private static int FieldIndex(string seg, string key)
        {
            if (key.StartsWith("field", StringComparison.Ordinal) && int.TryParse(key[5..], out var k)) return k;
            if (Segs.TryGetValue(seg, out var a))
                for (int i = 0; i < a.Length; i++) { var s = a[i]; var j = s.IndexOf(':'); if ((j < 0 ? s : s[..j]) == key) return i + 1; }
            // key with a numeric suffix added for a duplicate name
            var t = key.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
            return t != key && t.Length > 0 ? FieldIndex(seg, t) : 0;
        }

        private static int CompIndex(string? type, string key)
        {
            if (key.StartsWith("component", StringComparison.Ordinal) && int.TryParse(key[9..], out var k)) return k;
            if (type != null && Types.TryGetValue(type, out var c)) { var i = Array.IndexOf(c, key); if (i >= 0) return i + 1; }
            return 0;
        }

        private static string Join(JsonNode? n, Func<string, int> idx, char sep)
        {
            if (n == null) return "";
            if (n is JsonObject o)
            {
                var d = new SortedDictionary<int, string>();
                foreach (var p in o)
                {
                    var i = idx(p.Key); if (i <= 0) continue;
                    d[i] = p.Value is JsonObject so ? SubJoin(so) : p.Value?.ToString() ?? "";
                }
                if (d.Count == 0) return "";
                var parts = new string[d.Keys.Max()];
                for (int i = 0; i < parts.Length; i++) parts[i] = d.TryGetValue(i + 1, out var s) ? s : "";
                return string.Join(sep, parts);
            }
            return n.ToString();
        }

        private static string SubJoin(JsonObject o)
        {
            var d = new SortedDictionary<int, string>();
            foreach (var p in o) if (p.Key.StartsWith("subComponent") && int.TryParse(p.Key[12..], out var i)) d[i] = p.Value?.ToString() ?? "";
            if (d.Count == 0) return "";
            var parts = new string[d.Keys.Max()];
            for (int i = 0; i < parts.Length; i++) parts[i] = d.TryGetValue(i + 1, out var s) ? s : "";
            return string.Join("&", parts);
        }

        /// <summary>Segments list (as written by Build) back to pipe-delimited HL7 v2.</summary>
        public static string ToEr7(JsonArray segments)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var sj in segments.OfType<JsonObject>())
            {
                var seg = sj["segment"]?.GetValue<string>() ?? ""; if (seg.Length == 0) continue;
                if (sj["fields"] is not JsonObject fo) continue;
                var d = new SortedDictionary<int, string>();
                var pos = sj["positions"] as JsonObject;
                foreach (var p in fo)
                {
                    var n = pos != null && pos[p.Key] != null ? pos[p.Key]!.GetValue<int>() : FieldIndex(seg, p.Key); if (n <= 0) continue;
                    var type = pos != null && pos[p.Key] != null ? Realign.First(r => r.seg == seg && r.pos == n && r.name == p.Key).type : FieldSpec(seg, n).type;
                    string text;
                    if (p.Value is JsonArray reps) text = string.Join("~", reps.Select(r => Join(r, k => CompIndex(type, k), '^')));
                    else text = Join(p.Value, k => CompIndex(type, k), '^');
                    d[n] = text;
                }
                int max = d.Count == 0 ? 0 : d.Keys.Max();
                var f = new string[max];
                for (int i = 0; i < max; i++) f[i] = d.TryGetValue(i + 1, out var s) ? s : "";
                if (seg == "MSH")
                {
                    var enc = f.Length > 1 && f[1].Length > 0 ? f[1] : "^~\\&";
                    var rest = f.Skip(2);
                    sb.Append("MSH|").Append(enc).Append('|').Append(string.Join("|", rest)).Append('\r');
                }
                else sb.Append(seg).Append('|').Append(string.Join("|", f)).Append('\r');
            }
            return sb.ToString();
        }
    }
}
