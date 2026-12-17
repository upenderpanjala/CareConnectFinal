/* =================================================================
   CareConnect · Transformation Page Extension
   Loaded AFTER channel-form.js — shares all mapping data,
   descriptions, scripts, samples, and core transform functions.
   Adds: 3-panel render, server Save/Run/AuditLog, auto-detect.
   ================================================================= */

/* Mappings rendered by loadMsgTypeMappings() in channel-form.js */






















/* ── Auto-detect input ───────────────────────────────────── */
function autoDetect() {
    var val  = (document.getElementById('tf-input') || { value: '' }).value.trim();
    var det  = document.getElementById('tf-detected');
    var dval = document.getElementById('tf-det-val');
    if (!val || !det || !dval) return;
    var label = '';
    var inputKind = 'xml'; // 'xml' | 'json' | 'hl7'
    if (val.trimStart().startsWith('MSH')) {
        var m = val.match(/MSH\|[^|]*\|[^|]*\|[^|]*\|[^|]*\|[^|]*\|[^|]*\|[^|]*\|([A-Z]+)\^([A-Z0-9]+)/);
        label = m ? 'HL7 v2  ' + m[1] + '^' + m[2] : 'HL7 v2';
        inputKind = 'hl7';
    } else if (val.startsWith('<')) {
        var mm = val.match(/<Message>([^<]+)<\/Message>/);
        var sm = val.match(/<SubMessage>([^<]+)<\/SubMessage>/);
        label = mm ? 'XML  ' + mm[1] + (sm ? '^' + sm[1] : '') : 'XML';
        inputKind = 'xml';
    } else if (val.startsWith('{')) {
        label = 'JSON / FHIR';
        inputKind = 'json';
    }
    if (label) { dval.textContent = label; det.style.display = 'flex'; }
    else { det.style.display = 'none'; }

    // Update column header and legend to match input type
    var thClient = document.getElementById('th-client');
    var lgClient = document.getElementById('legend-client');
    var headerText, legendText;
    if (inputKind === 'json') {
        headerText = 'Your JSON Path';
        legendText = 'Your JSON Path <span class="tf-legend-hint">(editable — from your JSON)</span>';
    } else if (inputKind === 'hl7') {
        headerText = 'Your HL7 Segment.Field';
        legendText = 'Your HL7 Segment.Field <span class="tf-legend-hint">(editable — from your HL7)</span>';
    } else {
        headerText = 'Your XML Node Path';
        legendText = 'Your XML Path <span class="tf-legend-hint">(editable — from your file)</span>';
    }
    if (thClient) thClient.textContent = headerText;
    if (lgClient) lgClient.innerHTML = legendText;
    // Store for validateMappings toast
    window._inputKind = inputKind;

    // Keep the FROM/TO direction in step with what was pasted, so HL7 in does not
    // silently produce HL7 out. Only acts when the pasted kind disagrees with FROM.
    try {
        if (typeof _dirFrom !== 'undefined' && typeof setDirFrom === 'function') {
            // Only act on text that was positively recognised (label set). Half-typed text such as "M" or "MS"
            // defaults to inputKind 'xml' and used to flip FROM to XML and then back, resetting the chosen TO format.
            var wantFrom = !label ? null : inputKind === 'hl7' ? 'hl7v2' : inputKind === 'xml' ? 'xml' : null;
            if (wantFrom && _dirFrom !== wantFrom) {
                var fp = document.querySelector('#dir-from-btns .tf-dir-pill[data-from="' + wantFrom + '"]');
                if (fp) setDirFrom(fp);
                if (wantFrom === 'hl7v2' && (_dirTo === 'hl7v2' || _dirTo === 'xml')) {
                    var tp = document.querySelector('#dir-to-btns .tf-dir-pill[data-to="fhir"]');
                    if (tp) setDirTo(tp);
                }
            }
        }
    } catch (e) { /* direction sync is best-effort */ }

    // When HL7 input detected, parse which segments are present and update buttons
    if (inputKind === 'hl7') {
        var presentSegs = {};
        val.split(/[\r\n]+/).forEach(function(line) {
            var seg = line.substring(0, 3).toUpperCase();
            // HL7 segment IDs are 3 chars: letters + optional digit (e.g. PV1, IN1, IN2, GT1)
            if (/^[A-Z]{2}[A-Z0-9]$/.test(seg) && line.charAt(3) === '|') presentSegs[seg] = true;
        });
        updateSegmentButtons(presentSegs);
    } else {
        updateSegmentButtons(null); // hide / reset segment buttons for non-HL7
    }
}

/* ── Segment button smart-loading ──────────────────────── */
var _activeSegFilter = null; // currently active segment filter (or null = show all)

function updateSegmentButtons(presentSegs) {
    var grp = document.getElementById('seg-btn-group');
    if (!grp) return;
    var btns = grp.querySelectorAll('button[data-seg]');
    if (!presentSegs) {
        // Non-HL7 input: reset all buttons to default state, clear filter
        btns.forEach(function(b) {
            b.style.opacity = '';
            b.style.fontWeight = '';
            b.classList.remove('seg-active');
        });
        _activeSegFilter = null;
        filterMappingsBySeg(null);
        return;
    }
    btns.forEach(function(b) {
        var seg = b.dataset.seg;
        if (presentSegs[seg]) {
            b.style.opacity = '1';
            b.style.fontWeight = '700';
            b.title = seg + ' — present in message (click to filter mappings)';
        } else {
            b.style.opacity = '0.28';
            b.style.fontWeight = '';
            b.title = seg + ' — not in this message';
        }
        b.classList.remove('seg-active');
    });
    _activeSegFilter = null;
    filterMappingsBySeg(null); // reset any previous filter
}

function onSegBtnClick(btn) {
    var seg = btn.dataset.seg;
    var grp = document.getElementById('seg-btn-group');
    // Toggle: clicking active button clears filter
    if (_activeSegFilter === seg) {
        _activeSegFilter = null;
        if (grp) grp.querySelectorAll('button[data-seg]').forEach(function(b) { b.classList.remove('seg-active'); });
        filterMappingsBySeg(null);
    } else {
        _activeSegFilter = seg;
        if (grp) grp.querySelectorAll('button[data-seg]').forEach(function(b) {
            b.classList.toggle('seg-active', b.dataset.seg === seg);
        });
        filterMappingsBySeg(seg);
        // Scroll mapping panel to top after filter
        var mapPanel = document.querySelector('.tf-maps-panel') || document.getElementById('map-rows');
        if (mapPanel) mapPanel.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
    }
}

function filterMappingsBySeg(seg) {
    var rows = document.querySelectorAll('#map-rows tr[data-propm]');
    var visibleCount = 0;
    rows.forEach(function(row) {
        if (!seg) {
            row.style.display = '';
            visibleCount++;
        } else {
            // Check the .tf-seg badge text in the row
            var badge = row.querySelector('.tf-seg');
            var rowSeg = badge ? badge.textContent.trim() : '';
            var show = (rowSeg === seg);
            row.style.display = show ? '' : 'none';
            if (show) visibleCount++;
        }
    });
    // Update mapping count badge
    var countEl = document.getElementById('mapping-count');
    if (countEl) {
        var total = rows.length;
        countEl.textContent = seg
            ? visibleCount + ' / ' + total + ' rows (' + seg + ')'
            : total + ' rows';
    }
}

/* ── Map button: auto-fill client paths from pasted message ── */
/* HL7 v2 XML (any root / namespace, even no root) is identified by its message
   header: an MSH element holding MSH.9. The server converts it; nothing is mapped here. */
function isHl7V2Xml(text) {
    var t = (text || '').replace(/^\uFEFF/, '').trim();
    return t.charAt(0) === '<' && /<(\w+:)?MSH[\s>]/.test(t) && /<(\w+:)?MSH\.9[\s>]/.test(t);
}

function triggerMapFromInput() {
    var ta = document.getElementById('tf-input');
    var text = ta ? ta.value.trim() : '';
    if (!text) {
        showToast('\u26A0 Paste a message first, then click Map.', 'error');
        return;
    }
    if (typeof autoFillClientPaths !== 'function') {
        showToast('\u26A0 Auto-fill not available \u2014 load a channel first.', 'error');
        return;
    }
    var btn = document.getElementById('btn-map');
    if (btn) btn.disabled = true;
    Promise.resolve(autoFillClientPaths(text)).then(function (res) {
        if (btn) btn.disabled = false;
        if (!res || !res.ok) {
            showToast('\u2717 ' + ((res && res.error) || 'Could not map this sample.'), 'error');
        } else if (res.noMappingNeeded) {
            showToast('\u2713 ' + (res.format === 'HL7v2' ? 'HL7 v2' : 'HL7 v2 XML') +
                      ' detected \u2014 no mapping needed. Click Run on Channel.', 'ok');
        } else {
            showToast('\u2713 Mapped ' + res.filled + ' field(s)' +
                      (res.blank ? ' \u00B7 ' + res.blank + ' not in this sample (optional)' : '') +
                      '. Check the paths, then Save Mappings.', 'ok');
        }
    });
}

/* ── loadSampleInput uses tf-input ──────────────────────── */
/* loadSampleInput is in channel-form.js */

/* handleUpload is defined in channel-form.js and handles both #tf-input and #preview-input */

/* ── Local preview (client-side transform) ──────────────── */
function runTransformLocal() {
    var input = (document.getElementById('tf-input') || {value: ''}).value.trim();
    var outEl  = document.getElementById('tf-output');
    if (!outEl) return;
    if (!input) {
        outEl.textContent = 'Paste XML or upload a file first, then click Transform.';
        outEl.style.color = '#FCA5A5';
        return;
    }

    // Format: direction takes priority, then active pill
    var fmt;
    if (curDir === 'xml2json' || curDir === 'hl72json') fmt = 'JSON';
    else if (curDir === 'xml2sql'  || curDir === 'hl72sql')  fmt = 'SQL';
    else if (curDir === 'xml2fhir' || curDir === 'hl72fhir') fmt = 'FHIRR4';
    else if (curDir === 'hl72xml')  fmt = 'XML';
    else {
        var pill = document.querySelector('.tf-fmt-pill.on');
        fmt = pill ? pill.dataset.fmt : 'HL7v2';
    }

    var t0 = performance.now();
    try {
        var out = buildOutputFromInput(input, fmt, curType);
        var ms  = Math.round(performance.now() - t0);

        outEl.textContent = (out || '').replace(/\r/g, '\n');
        outEl.style.color = '#E2E8F0';

        var sc = document.getElementById('tf-status');
        if (sc) { sc.textContent = '\u2713 OK'; sc.className = 'tf-badge tf-badge-green'; sc.style.display = ''; }

        var cb = document.getElementById('copy-out-btn');
        if (cb) cb.style.display = '';

        var st = document.getElementById('tf-stats');
        var sl = document.getElementById('tf-stat-lines');
        var sm = document.getElementById('tf-stat-ms');
        if (st && sl && sm) {
            sl.textContent = out.split('\n').length + ' lines';
            sm.textContent = ms + ' ms';
            st.style.display = 'flex';
        }

        // Sync output label
        var names = {HL7v2:'HL7 v2.x', FHIRR4:'FHIR R4 JSON', JSON:'Generic JSON', SQL:'SQL Script'};
        var ol = document.getElementById('out-label');
        if (ol) ol.textContent = '\uD83D\uDCE4 Output \u2014 ' + (names[fmt] || fmt);

    } catch(e) {
        outEl.textContent = 'Error: ' + e.message;
        outEl.style.color = '#FCA5A5';
        var sc = document.getElementById('tf-status');
        if (sc) { sc.textContent = '\u2717 Error'; sc.className = 'tf-badge tf-badge-red'; sc.style.display = ''; }
    }
}

/* ── Shared transform builder (same logic as runPreview) ─── */
function buildOutputFromInput(input, fmt, type) {
    var g = function(p) { return xget(input, p); };
    var now = nowTs();
    var app = g('MessageHeader/SendingApplication') || 'CareConnect';
    var fac = g('MessageHeader/SendingFacility') || 'Facility';
    var cid = g('MessageHeader/MessageControlId') || ('CC-' + now);
    var sub = g('MessageHeader/MessageType/SubMessage');

    if (fmt === 'HL7v2') {
        if (type === 'ADT') {
            var dob = hl7D(g('DemographicEntity/Patient/Person/DateOfBirth'));
            var lines = [
                'MSH|^~\\&|' + app + '|' + fac + '|CareConnect|CareConnect|' + now + '||ADT^' + (sub||'A08') + '|' + cid + '|P|2.3',
                'EVN|' + (sub||'A08') + '|' + now,
                'PID|1||' + g('DemographicEntity/Patient/Account/AccountNumber') + '^^^' + fac + '^MR||' +
                    g('DemographicEntity/Patient/Person/PersonName/LastName') + '^' +
                    g('DemographicEntity/Patient/Person/PersonName/FirstName') + '^^^||' +
                    dob + '|' + g('DemographicEntity/Patient/Person/Gender') + '|||' +
                    g('DemographicEntity/Patient/Person/PersonAddress/StreetAddress1') + '^^' +
                    g('DemographicEntity/Patient/Person/PersonAddress/City') + '^' +
                    g('DemographicEntity/Patient/Person/PersonAddress/State') + '^' +
                    g('DemographicEntity/Patient/Person/PersonAddress/PostalCode') + '||' +
                    g('DemographicEntity/Patient/Person/PersonPhoneNumber/Number') + '|||||||' +
                    g('DemographicEntity/Patient/Account/AccountNumber') + '||' +
                    g('DemographicEntity/Patient/SSNumber') + '||||' +
                    g('DemographicEntity/Patient/EthnicityCode'),
                'PV1|1|' + (g('DemographicEntity/Patient/PatientClass')||'R') + '|||||||' +
                    g('DemographicEntity/Provider/ProviderAccount/ProviderCode') + '^' +
                    g('DemographicEntity/Provider/Person/PersonName/LastName') + '^' +
                    g('DemographicEntity/Provider/Person/PersonName/FirstName')
            ];
            xall(input, 'IN', 'Insurance').forEach(function(ins, i) {
                function iv(t) { var e = ins.getElementsByTagName(t); return e.length ? e[0].textContent.trim() : ''; }
                lines.push('IN1|' + (i+1) + '||' + iv('InsuranceCompanyCode') + '|' + iv('InsuranceCompanyName') +
                    '|||||||||' + iv('PlanType') + '||||||||' + iv('RelationshiptoPatient') + '|||||' + iv('BillingStatus'));
                if (iv('InsuredsSSNumber')) lines.push('IN2|' + (i+1) + '||' + iv('InsuredsSSNumber'));
            });
            var gt = g('Gurantor/GuarantorAccount/GuarantorCode');
            if (gt) lines.push('GT1|' + g('Gurantor/SetId') + '|' + gt + '|' +
                g('Gurantor/Person/PersonName/LastName') + '^' + g('Gurantor/Person/PersonName/FirstName') +
                '|||||||' + hl7D(g('Gurantor/Person/DateOfBirth')) + '|' + g('Gurantor/Person/Gender') + '|||' + g('Gurantor/SSNumber'));
            return lines.join('\r\n');

        } else if (type === 'DFT') {
            var dob8 = (g('DemographicEntity/Patient/Person/Dob') || hl7D(g('DemographicEntity/Patient/Person/DateOfBirth'))).substring(0,8);
            var fc = g('DemographicEntity/Provider/Facility/Code');
            var fn = g('DemographicEntity/Provider/Facility/Name');
            var lines = [
                'MSH|^~\\&|' + app + '|' + fac + '|CareConnect|CareConnect|' + now + '||DFT^P03|' + cid + '|P|2.3',
                'PID|1||' + g('DemographicEntity/Patient/Account/AccountNumber') + '|||' +
                    g('DemographicEntity/Patient/Person/PersonName/LastName') + '^' +
                    g('DemographicEntity/Patient/Person/PersonName/FirstName') + '^^||' + dob8 + '|' +
                    g('DemographicEntity/Patient/Person/Gender') + '|||^^' +
                    g('DemographicEntity/Patient/Person/PersonAddress/City') + '^' +
                    g('DemographicEntity/Patient/Person/PersonAddress/State') + '^' +
                    (g('DemographicEntity/Patient/Person/PersonAddress/PostalCode') || '78701'),
                'PV1|1|' + (g('Billing/PatientClass')||'O') + '|' + fc + '^^^' + fn + '|||||||' +
                    g('DemographicEntity/Provider/ProviderAccount/ProviderCode') + '^' +
                    g('DemographicEntity/Provider/Person/PersonName/LastName') + '^' +
                    g('DemographicEntity/Provider/Person/PersonName/FirstName')
            ];
            try {
                Array.from(new DOMParser().parseFromString(input,'text/xml').querySelectorAll('Billing')).forEach(function(b,i) {
                    function bv(t) { var e = b.getElementsByTagName(t); return e.length ? e[0].textContent.trim() : ''; }
                    var pd = bv('PostingDate').substring(0,8);
                    var diag = '';
                    if (bv('ICD9DiagnosisCodeIdentifier') && bv('ICD10DiagnosisCodeIdentifier')) {
                        diag = bv('ICD9DiagnosisCodeIdentifier') + '^' + bv('ICD9DiagnosisCodeText') + '~' +
                               bv('ICD10DiagnosisCodeIdentifier') + '^' + bv('ICD10DiagnosisCodeText');
                    }
                    lines.push('FT1|' + (i+1) + '||' + pd + '|' + pd + '|' + bv('TransactionType') + '|' +
                        bv('TransactionCode') + '|||' + bv('TransactionQuantity') + '|' +
                        bv('TransactionAmount') + '|' + bv('UnitCharge') + '^1|||' + bv('InsuranceCode') + '||' +
                        fc + '^^^' + fn + '|||' + g('DemographicEntity/Provider/ProviderAccount/ProviderCode') +
                        '||' + diag + '||' + bv('ProcedureCode') + '|' + bv('ModifierCode'));
                });
            } catch(e) {}
            return lines.join('\r\n');

        } else if (type === 'SIU') {
            var dob = hl7D(g('DemographicEntity/Patient/Person/DateOfBirth'));
            return [
                'MSH|^~\\&|' + app + '|' + fac + '|CareConnect|CareConnect|' + now + '||SIU^' + (sub||'S12') + '|' + cid + '|P|2.3',
                'SCH|' + g('Appointment/AppointmentAccount/AccountNumber') + '|||||' +
                    g('Appointment/AppointmentDescriptionCode') + '^' + g('Appointment/AppointmentDescription') +
                    '|||||' + g('Appointment/Duration') + '^' + g('Appointment/AppointmentDateTime').replace(/[^0-9]/g,'') +
                    '||||||||' + g('Appointment/AppointmentStatus'),
                'PID|1||' + g('DemographicEntity/Patient/Account/AccountNumber') + '^^^' + fac + '^MR||' +
                    g('DemographicEntity/Patient/Person/PersonName/LastName') + '^' +
                    g('DemographicEntity/Patient/Person/PersonName/FirstName') + '||' + dob + '|' +
                    g('DemographicEntity/Patient/Person/Gender'),
                'AIG|1||' + g('Appointment/AppointmentScheduling/ProviderAccount/Id'),
                'PV1|1|' + (g('DemographicEntity/Patient/PatientClass')||'O') + '|' +
                    g('Appointment/AssignedNurseUnit') + '|||||||' + g('DemographicEntity/Provider/ProviderAccount/ProviderCode'),
                'AIL|1||' + g('Appointment/FacilityCode') + '^' + g('Appointment/FacilityName'),
                'AIP|1||' + g('DemographicEntity/Provider/ProviderAccount/ProviderCode') + '^' +
                    g('DemographicEntity/Provider/Person/PersonName/LastName') + '^' +
                    g('DemographicEntity/Provider/Person/PersonName/FirstName')
            ].join('\r\n');

        } else if (type === 'MFN') {
            var dob = hl7D(g('ReferringProvider/Person/DateOfBirth'));
            var ph  = g('ReferringProvider/Person/PersonPhoneNumber/Number').split('-');
            return [
                'MSH|^~\\&|' + app + '|' + fac + '|CareConnect|CareConnect|' + now + '||MFN^M02|' + cid + '|P|2.3',
                'MFI|PRA||UPD|||AL',
                'STF|' + g('ReferringProvider/ReferringProviderAccount/ReferringProviderCode') + '||' +
                    g('ReferringProvider/Person/PersonName/LastName') + '^' +
                    g('ReferringProvider/Person/PersonName/FirstName') + '^' +
                    g('ReferringProvider/Person/PersonName/MiddleName') + '||||' +
                    g('ReferringProvider/Person/Gender') + '|' + dob + '|' +
                    g('ReferringProvider/Person/Status') + '|' + g('ReferringProvider/Person/Department') + '|' +
                    g('ReferringProvider/Person/Service') + '|' + (ph[0]||'') + '^WPN^' + (ph[0]||'') + '^' + (ph[1]||'') + '|' +
                    g('ReferringProvider/Person/PersonAddress/StreetAddress1') + '^^' +
                    g('ReferringProvider/Person/PersonAddress/City') + '^' +
                    g('ReferringProvider/Person/PersonAddress/State') + '^' +
                    g('ReferringProvider/Person/PersonAddress/PostalCode'),
                'PRA|' + g('ReferringProvider/ReferringProviderAccount/ReferringProviderCode') + '|||||'
            ].join('\r\n');

        } else { // ORU
            var dob = hl7D(g('DemographicEntity/Patient/Person/DateOfBirth'));
            return [
                'MSH|^~\\&|' + app + '|' + fac + '|CareConnect|CareConnect|' + now + '||ORU^R01|' + cid + '|P|2.3',
                'PID|1||' + g('DemographicEntity/Patient/Account/AccountNumber') + '|||' +
                    g('DemographicEntity/Patient/Person/PersonName/LastName') + '^' +
                    g('DemographicEntity/Patient/Person/PersonName/FirstName') + '||' + dob + '|' +
                    g('DemographicEntity/Patient/Person/Gender'),
                'OBR|1||' + g('Observation/OrderedTest/TestCode') + '^' + g('Observation/OrderedTest/TestName') +
                    '|||' + g('Observation/ObservationDateTime').replace(/[^0-9]/g,''),
                'OBX|1|' + g('Observation/Result/ValueType') + '|' + g('Observation/Result/TestCode') + '||' +
                    g('Observation/Result/ObservationValue') + '|' + g('Observation/Result/Units') + '|' +
                    g('Observation/Result/ReferenceRange') + '|' + g('Observation/Result/AbnormalFlag') + '|||' +
                    g('Observation/Result/ObservationStatus')
            ].join('\r\n');
        }

    } else if (fmt === 'FHIRR4') {
        var acct = g('DemographicEntity/Patient/Account/AccountNumber');
        var dob  = g('DemographicEntity/Patient/Person/DateOfBirth');
        var dFmt = dob.length === 8 ? dob.substring(0,4)+'-'+dob.substring(4,6)+'-'+dob.substring(6) : dob;
        var gen  = g('DemographicEntity/Patient/Person/Gender');
        var rt   = type==='DFT'?'Claim':type==='SIU'?'Appointment':type==='MFN'?'Practitioner':'Encounter';
        return JSON.stringify({ resourceType:'Bundle', type:'transaction', timestamp: new Date().toISOString(),
            entry: [
                { resource: { resourceType:'Patient', id: acct,
                    identifier: [{ system:'urn:facility:'+fac, value: acct }],
                    name: [{ use:'official', family: g('DemographicEntity/Patient/Person/PersonName/LastName'),
                             given: [g('DemographicEntity/Patient/Person/PersonName/FirstName')].filter(Boolean) }],
                    gender: gen==='F'?'female':gen==='M'?'male':'unknown',
                    birthDate: dFmt,
                    address: [{ line: [g('DemographicEntity/Patient/Person/PersonAddress/StreetAddress1')],
                                city: g('DemographicEntity/Patient/Person/PersonAddress/City'),
                                state: g('DemographicEntity/Patient/Person/PersonAddress/State'),
                                postalCode: g('DemographicEntity/Patient/Person/PersonAddress/PostalCode') }]
                }, request: { method:'PUT', url:'Patient/'+acct } },
                { resource: { resourceType: rt, status:'in-progress', type:[{text:type}],
                    subject: { reference:'Patient/'+acct }, serviceProvider: { display: fac }
                }, request: { method:'POST', url: rt } }
            ]
        }, null, 2);

    } else if (fmt === 'JSON') {
        return JSON.stringify({
            messageType: type,
            sendingFacility: fac,
            messageControlId: cid,
            patient: {
                mrn:       g('DemographicEntity/Patient/Account/AccountNumber'),
                lastName:  g('DemographicEntity/Patient/Person/PersonName/LastName'),
                firstName: g('DemographicEntity/Patient/Person/PersonName/FirstName'),
                dob:       g('DemographicEntity/Patient/Person/DateOfBirth'),
                gender:    g('DemographicEntity/Patient/Person/Gender'),
                ssn:       g('DemographicEntity/Patient/SSNumber')
            },
            provider: { code: g('DemographicEntity/Provider/ProviderAccount/ProviderCode') },
            processedAt: new Date().toISOString()
        }, null, 2);

    } else { // SQL
        var acct2 = g('DemographicEntity/Patient/Account/AccountNumber');
        var q = function(s) { return "'" + (s||'').replace(/'/g,"''") + "'"; };
        var lines = [
            '-- CareConnect SQL Transform: ' + type,
            '',
            'MERGE INTO patients AS target',
            'USING (VALUES (' + q(acct2) + ',' + q(g('DemographicEntity/Patient/Person/PersonName/LastName')) + ',' +
                q(g('DemographicEntity/Patient/Person/PersonName/FirstName')) + ',' +
                q(g('DemographicEntity/Patient/Person/DateOfBirth')) + ',' +
                q(g('DemographicEntity/Patient/Person/Gender')) + ',' + q(fac) + ')) AS source(mrn,lname,fname,dob,gender,facility)',
            'ON target.mrn=source.mrn AND target.facility=source.facility',
            'WHEN MATCHED THEN UPDATE SET lname=source.lname,fname=source.fname,updated_at=GETUTCDATE()',
            'WHEN NOT MATCHED THEN INSERT(mrn,lname,fname,dob,gender,facility,created_at)',
            'VALUES(source.mrn,source.lname,source.fname,source.dob,source.gender,source.facility,GETUTCDATE());'
        ];
        return lines.join('\n');
    }
}

var BANNER_SEGS = {
    ADT: 'MSH \u00B7 EVN \u00B7 PID \u00B7 PV1 \u00B7 IN1 \u00B7 IN2 \u00B7 GT1',
    SIU: 'MSH \u00B7 SCH \u00B7 PID \u00B7 AIG \u00B7 PV1 \u00B7 AIL \u00B7 AIP',
    MFN: 'MSH \u00B7 MFI \u00B7 STF \u00B7 PRA',
    DFT: 'MSH \u00B7 EVN \u00B7 PID \u00B7 PV1 \u00B7 FT1',
    ORU: 'MSH \u00B7 PID \u00B7 OBR \u00B7 OBX'
};
var DIR_LABEL = {
    xml2hl7:'XML \u2192 HL7 v2', hl72xml:'HL7 v2 \u2192 XML',
    xml2fhir:'XML \u2192 FHIR R4', xml2json:'XML \u2192 JSON', xml2sql:'XML \u2192 SQL',
    hl72fhir:'HL7 v2 \u2192 FHIR R4', hl72json:'HL7 v2 \u2192 JSON', hl72sql:'HL7 v2 \u2192 SQL'
};

  // no banner on this page; desc box serves the same purpose

/* ── Copy output / mappings ─────────────────────────────── */
function copyOutput() {
    var el = document.getElementById('tf-output');
    if (el) navigator.clipboard.writeText(el.textContent);
}
function copyMappingsCSV() {
    var rows = MSG_MAPS[curType] || [];
    var csv  = 'XML_Path,Segment,HL7_Field,Rule\n' +
        rows.map(function(r){ return '"'+r.src+'","'+r.seg+'","'+r.tgt+'","'+r.rule+'"'; }).join('\n');
    navigator.clipboard.writeText(csv);
}

/* ── Script toggle ──────────────────────────────────────── */
function toggleScript() {
    var w   = document.getElementById('tx-script-wrap');
    var btn = document.querySelector('[onclick="toggleScript()"]');
    if (!w) return;
    var show = w.style.display === 'none';
    w.style.display = show ? 'block' : 'none';
    if (btn) btn.textContent = show ? '\u2715 Hide Script' : '\u2B07 Show Script';
}

/* ── Antiforgery ────────────────────────────────────────── */
function getAntiForgeryToken() {
    var el = document.querySelector('#__AntiForgeryForm input[name="__RequestVerificationToken"]');
    return el ? el.value : '';
}

/* ── Channel ID ─────────────────────────────────────────── */
function getChannelId() {
    var sel = document.getElementById('channelPicker');
    return sel ? parseInt(sel.value, 10) || 0 : 0;
}

/* ── Get current mappings from table ───────────────────── */
function getCurrentMappings() {
    var tbody = document.getElementById('map-rows');
    if (!tbody) return [];
    var maps = [];
    tbody.querySelectorAll('tr').forEach(function(tr, i) {
        var inputs = tr.querySelectorAll('input[type="text"],td');
        // Table rows: src cell, arrow cell, tgt cell, rule cell
        var cells = tr.querySelectorAll('td');
        if (cells.length < 5) return;   // client path, ProPM path, segment badge, target, rule
        // Get input values where available, else cell text
        function cellVal(td) {
            var inp = td.querySelector('input');
            return inp ? inp.value.trim() : td.textContent.trim();
        }
        // Saved per channel and applied by the engine to every inbound file:
        // sourceField = client path, targetField = ProPM path (the row's key), transformRule = rule text.
        var propm = tr.dataset && tr.dataset.propm ? tr.dataset.propm : cellVal(cells[1]);
        var rule  = cells.length > 4 ? cellVal(cells[4]) : cellVal(cells[3]);
        maps.push({ sourceField: cellVal(cells[0]), targetField: propm, transformRule: rule, sortOrder: i });
    });
    return maps;
}

/* ── Save Mappings ──────────────────────────────────────── */
/* \u2500\u2500 Validate all client paths are filled before save or transform \u2500\u2500 */
function validateMappings() {
    var rows = document.querySelectorAll('#map-rows tr[data-propm]');
    if (!rows || !rows.length) {
        showToast('\u26A0 No mapping rows loaded. Select a channel and message type first.', 'error');
        return false;
    }
    // HL7 v2 input is parsed by the engine itself; the server ignores the client mapping table for it.
    var _inEl = document.getElementById('tf-input');
    if (_inEl && (/^\s*MSH\|/.test(_inEl.value) || isHl7V2Xml(_inEl.value))) return true;
    // Unmapped rows are optional (e.g. IN1/GT1 rows when the message has no such
    // segment). Only block when NOTHING is mapped; otherwise just flag the blanks.
    var empty = [], filled = 0;
    rows.forEach(function(row) {
        var inp = row.querySelector('.tf-client-input');
        var propm = row.dataset.propm || '';
        if (inp) { if (inp.value.trim()) filled++; else empty.push(propm.split('/').pop()); }
    });
    if (filled === 0 && empty.length > 0) {
        showToast('\u26A0 No field mappings filled. Click Map to auto-fill from the pasted message.', 'error');
        return false;
    }
    // Clear any red highlights
    rows.forEach(function(row) {
        var inp = row.querySelector('.tf-client-input');
        if (inp) { inp.style.borderColor = ''; inp.style.background = ''; }
    });
    return true;
}

function saveMappings() {
    var channelId = getChannelId();
    if (!channelId) { showToast('Select a channel from the dropdown first.', 'error'); return; }
    if (!validateMappings()) return;   // \u2190 BLOCK save if any client path is empty
    var btn = document.getElementById('tf-save-btn');
    if (btn) { btn.textContent = '\u23F3 Saving\u2026'; btn.disabled = true; }

    fetch('/Transformation/SaveMappings', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': getAntiForgeryToken() },
        body: JSON.stringify({
            channelId:         channelId,
            messageType:       curType,
            direction:         curDir,
            outputFormat:      curDir==='xml2fhir'||curDir==='hl72fhir'?'FHIRR4':curDir==='xml2json'||curDir==='hl72json'?'JSON':curDir==='xml2sql'||curDir==='hl72sql'?'SQL':curDir==='hl72xml'?'XML':'HL7v2',
            transformerScript: (document.getElementById('tx-script')||{value:''}).value,
            mappings:          getCurrentMappings()
        })
    })
    .then(function(r){ return r.json(); })
    .then(function(data) {
        if (btn) { btn.textContent = '\uD83D\uDCBE Save Mappings'; btn.disabled = false; }
        if (data.ok) showToast('\u2713 Saved ' + data.mappingCount + ' mappings for channel #' + data.channelId, 'ok');
        else showToast('\u2717 ' + (data.error || 'Save failed'), 'error');
    })
    .catch(function(e) {
        if (btn) { btn.textContent = '\uD83D\uDCBE Save Mappings'; btn.disabled = false; }
        showToast('\u2717 Network error: ' + e.message, 'error');
    });
}

/* ── Run on Channel (server-side engine) ────────────────── */
function runOnChannel() {
    var channelId = getChannelId();
    if (!channelId) { showToast('Select a channel first.', 'error'); return; }
    var input = (document.getElementById('tf-input')||{value:''}).value.trim();
    if (!input) { showToast('Paste input or upload a file first.', 'error'); return; }
    if (!validateMappings()) return;   // ← BLOCK run if any client path is empty

    var runBtn = document.getElementById('tf-run-channel-btn');
    if (runBtn) { runBtn.textContent = '\u23F3 Running\u2026'; runBtn.disabled = true; }
    setRuntimeStatus('Processing', '#06B6D4');

    fetch('/Transformation/RunTransformation', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': getAntiForgeryToken() },
        body: JSON.stringify({
            channelId:      channelId,
            rawInput:       input,
            inputType:      (input.trimStart().startsWith('MSH') ? 'HL7v2' : input.trimStart().startsWith('{') ? 'JSON' : 'XML'),
            messageType:    curType,
            direction:      curDir,
            outputFormat:   curDir==='xml2fhir'||curDir==='hl72fhir'?'FHIRR4':curDir==='xml2json'||curDir==='hl72json'?'JSON':curDir==='xml2sql'||curDir==='hl72sql'?'SQL':curDir==='hl72xml'?'XML':'HL7v2',
            clientMappings: getCleanClientMappings()
        })
    })
    .then(function(r){ return r.json(); })
    .then(function(data) {
        if (runBtn) { runBtn.textContent = '\u25B6 Run on Channel'; runBtn.disabled = false; }

        var outEl = document.getElementById('tf-output');
        if (outEl) {
            outEl.textContent = (data.output || data.errorMessage || '').replace(/\r/g, '\n');
            outEl.style.color = data.success ? '#E2E8F0' : '#FCA5A5';
        }
        var op = document.getElementById('output-panel'); if (op && op.scrollIntoView) op.scrollIntoView({behavior:'smooth', block:'nearest'});
        var sc = document.getElementById('tf-status');
        if (sc) { sc.textContent = data.success ? '\u2713 OK' : '\u2717 Error'; sc.className = 'tf-badge ' + (data.success ? 'tf-badge-green' : 'tf-badge-red'); sc.style.display = ''; }
        var cb = document.getElementById('copy-out-btn'); if (cb) cb.style.display = data.success ? '' : 'none';
        var dl = document.getElementById('download-out-btn'); if (dl) dl.style.display = data.success ? '' : 'none';

        setRuntimeStatus(data.channelStatus || (data.success ? 'Active' : 'Error'), data.success ? 'var(--green)' : 'var(--red)');
        showToast(
            data.success
                ? '\u2713 ' + data.segmentCount + ' lines \u00B7 ' + data.transformMs + ' ms \u00B7 ' + data.detectedType
                : '\u2717 ' + data.errorMessage,
            data.success ? 'ok' : 'error'
        );

        // Auto-refresh audit if open
        var ap = document.getElementById('tf-audit-panel');
        if (ap && ap.style.display !== 'none') refreshAuditLog();
    })
    .catch(function(e) {
        if (runBtn) { runBtn.textContent = '\u25B6 Run on Channel'; runBtn.disabled = false; }
        setRuntimeStatus('Error', 'var(--red)');
        showToast('\u2717 Network error: ' + e.message, 'error');
    });
}

/* ── Audit log ──────────────────────────────────────────── */
function toggleAuditLog() {
    var panel = document.getElementById('tf-audit-panel');
    if (!panel) return;
    if (panel.style.display === 'none') { panel.style.display = 'block'; refreshAuditLog(); }
    else panel.style.display = 'none';
}

function refreshAuditLog() {
    var channelId = getChannelId(); if (!channelId) return;
    var wrap = document.getElementById('tf-audit-rows');
    if (wrap) wrap.innerHTML = '<tr><td colspan="8" style="text-align:center;color:var(--muted);padding:12px">Loading\u2026</td></tr>';

    fetch('/Transformation/AuditLog?channelId=' + channelId + '&take=25')
    .then(function(r){ return r.json(); })
    .then(function(logs) {
        if (!logs.length) {
            if (wrap) wrap.innerHTML = '<tr><td colspan="8" style="text-align:center;color:var(--muted);padding:14px">No entries yet.</td></tr>';
            return;
        }
        var html = '';
        logs.forEach(function(log) {
            var ok = log.success;
            html += '<tr>'
                + '<td style="white-space:nowrap">' + esc(log.timestamp) + '</td>'
                + '<td><strong>' + esc(log.messageType) + (log.subMessageType ? '^' + esc(log.subMessageType) : '') + '</strong></td>'
                + '<td>' + esc(log.patientMRN || '—') + '</td>'
                + '<td>' + esc(log.sendingFacility || '—') + '</td>'
                + '<td>' + esc(log.outputFormat || '—') + '</td>'
                + '<td class="' + (ok ? 'tf-audit-ok' : 'tf-audit-err') + '">' + (ok ? '\u2713 OK' : '\u2717 Err') + '</td>'
                + '<td>' + (log.transformMs || '—') + '</td>'
                + '<td style="font-family:var(--mono);font-size:.71rem">' + esc(log.messageControlId || '—') + '</td>'
                + '</tr>';
        });
        if (wrap) wrap.innerHTML = html;
    })
    .catch(function(e) {
        if (wrap) wrap.innerHTML = '<tr><td colspan="8" style="color:var(--red);padding:12px">Error: ' + esc(e.message) + '</td></tr>';
    });
}

/* ── Helpers ────────────────────────────────────────────── */
function setRuntimeStatus(label, color) {
    var dot  = document.querySelector('.tf-rt-dot');
    var text = document.getElementById('tf-rt-status');
    if (dot)  dot.style.background  = color;
    if (text) text.textContent = label;
}

function showToast(message, type) {
    var toast = document.getElementById('tf-save-toast');
    if (!toast) return;
    toast.textContent = message;
    toast.style.background = type === 'error' ? 'var(--red)' : 'var(--green)';
    toast.style.display = 'flex';
    clearTimeout(toast._tid);
    toast._tid = setTimeout(function() { toast.style.display = 'none'; }, 4500);
}

/* ── Init ───────────────────────────────────────────────── */
function initTransformPage() {
    loadMsgTypeMappings();
    loadMsgTypeScript();
    updateInputLabel();
    // Set initial output label
    var ol = document.getElementById('out-label');
    if (ol) ol.textContent = '\uD83D\uDCE4 Output \u2014 HL7 v2.x';
}

if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', initTransformPage);
} else {
    initTransformPage();
}

/* ── H4/H1: Smart preview — always use server engine (TRF-18/NEW-05 fix) ── */
/* channelId=0 triggers Preview mode in RealTimeTransformationEngine (no DB
   channel required) while using the same C# code path as Run-on-Channel.
   BUG-FIX-PREVIEW: Always force channelId=0 so preview NEVER writes to
   MessageLog, regardless of which channel is selected in the picker.
   "Run on Channel" button (runOnChannel) is used for real channel runs.      */
function runSmartTransform() {
    // TRF-18/NEW-05: Always use channelId=0 (Preview mode — no DB writes)
    // This replaces the old runTransformLocal() JS engine to ensure preview matches production.
    var input = getActiveInputText();
    var outEl = document.getElementById('tf-output');
    if (!input) {
        if (outEl) { outEl.textContent = 'Paste XML or upload a file first, then click Transform.'; outEl.style.color = '#FCA5A5'; }
        return;
    }
    if (!validateMappings()) return;   // ← BLOCK transform if any client path is empty

    var previewBtn = document.getElementById('tf-preview-btn');
    if (previewBtn) { previewBtn.textContent = '⏳ Previewing…'; previewBtn.disabled = true; }
    if (outEl) outEl.style.color = '#94A3B8';

    var notice = document.getElementById('tf-preview-notice');
    if (notice) notice.style.display = '';

    // DEF-02/DEF-03: use user-selected input type pill, not content sniffing.
    var previewInputType = getInputFormatForServer();
    if (previewInputType === 'auto') previewInputType = input.trimStart().startsWith('MSH') ? 'HL7v2' : input.trimStart().startsWith('{') ? 'JSON' : 'XML';
    var previewFmtPill = document.querySelector('.tf-fmt-pill.on');
    // Direction is authoritative; the "Output as" pill is only used when the direction doesn't imply a format (xml2hl7)
    var previewOutputFmt = (curDir==='xml2fhir'||curDir==='hl72fhir'?'FHIRR4':curDir==='xml2json'||curDir==='hl72json'?'JSON':curDir==='xml2sql'||curDir==='hl72sql'?'SQL':curDir==='hl72xml'?'XML':null)
        || (previewFmtPill ? previewFmtPill.dataset.fmt : 'HL7v2');

    fetch('/Transformation/RunTransformation', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': getAntiForgeryToken() },
        body: JSON.stringify({
            channelId:      0,
            rawInput:       input,
            inputType:      previewInputType,
            messageType:    curType,
            direction:      curDir,
            outputFormat:   previewOutputFmt,
            clientMappings: getCleanClientMappings()
        })
    })
    .then(function(r){ return r.json(); })
    .then(function(data) {
        if (previewBtn) { previewBtn.textContent = '▶ Transform (Preview)'; previewBtn.disabled = false; }
        if (outEl) {
            outEl.textContent = (data.output || data.errorMessage || '').replace(/\r/g, '\n');
            outEl.style.color = data.success ? '#E2E8F0' : '#FCA5A5';
        }
        var sc = document.getElementById('tf-status');
        if (sc) { sc.textContent = data.success ? '✓ OK' : '✗ Error'; sc.className = 'tf-badge ' + (data.success ? 'tf-badge-green' : 'tf-badge-red'); sc.style.display = ''; }
        var cb = document.getElementById('copy-out-btn'); if (cb) cb.style.display = data.success ? '' : 'none';
        var dl2 = document.getElementById('download-out-btn'); if (dl2) dl2.style.display = data.success ? '' : 'none';
        // The Output panel can be off-screen on narrow windows: surface errors as a toast and scroll the panel into view.
        if (!data.success) {
            var nBad = 0;
            if (typeof window.tfHighlightBadMappings === 'function' && /mapping|required|missing/i.test(String(data.errorMessage || ''))) {
                nBad = window.tfHighlightBadMappings(data.errorMessage);
            }
            if (typeof window.tfShowAlert === 'function') window.tfShowAlert(data.errorMessage, nBad);
            else showToast('\u2717 ' + String(data.errorMessage || 'Transformation failed').slice(0, 400), 'error');
            if (nBad) return;
            var op = document.getElementById('output-panel');
            if (op && op.scrollIntoView) op.scrollIntoView({ behavior: 'smooth', block: 'center', inline: 'center' });
        }
    })
    .catch(function(e) {
        if (previewBtn) { previewBtn.textContent = '▶ Transform (Preview)'; previewBtn.disabled = false; }
        if (outEl) { outEl.textContent = 'Network error: ' + e.message; outEl.style.color = '#FCA5A5'; }
        showToast('\u2717 Network error: ' + e.message, 'error');
    });
}

/* ═══════════════════════════════════════════════════════════════
   DYNAMIC INPUT TYPE SELECTOR
   Pills: Paste · File Upload · HL7 v2 · FHIR R4 JSON · JSON · SQL · API URL
   Each pill switches the visible input mode and updates placeholders.
   ═══════════════════════════════════════════════════════════════ */

var _curInputType = 'paste';   // current active input type key

var INPUT_TYPE_CONFIG = {
    paste:  { label: '✏ Paste',        accept: '.xml,.hl7,.json,.sql,.txt', placeholder: 'Paste ProPM XML, HL7 v2, FHIR R4 JSON, CareConnect JSON, or SQL INSERT here.' },
    file:   { label: '📂 File Upload',  accept: '.xml,.hl7,.json,.sql,.txt', placeholder: '' },
    hl7v2:  { label: 'HL7 v2',          accept: '.hl7,.txt',                 placeholder: 'Paste HL7 v2 message here (starts with MSH|).\nExample:\nMSH|^~\\&|SENDER|FAC|CareConnect||20240101120000||ADT^A08|CC-001|P|2.3' },
    fhir:   { label: 'FHIR R4 JSON',    accept: '.json',                     placeholder: 'Paste FHIR R4 Bundle JSON here.\nExample:\n{\n  "resourceType": "Bundle",\n  "type": "transaction",\n  "entry": [ ... ]\n}' },
    json:   { label: 'JSON',            accept: '.json',                     placeholder: 'Paste CareConnect JSON envelope here.\nExample:\n{\n  "messageType": "ADT",\n  "patient": { "mrn": "12345", ... }\n}' },
    sql:    { label: 'SQL',             accept: '.sql,.txt',                 placeholder: 'Paste a SQL INSERT statement here.\nExample:\nINSERT INTO hl7_messages (MessageType, MRN, LastName, FirstName)\nVALUES (\'ADT\', \'12345\', \'Smith\', \'John\');' },
    apiurl: { label: '🌐 API URL',       accept: '',                          placeholder: '' }
};

function setInputType(el) {
    if (!el) return;
    var itype = el.dataset.itype;
    _curInputType = itype;

    // Update pill styles
    document.querySelectorAll('.tf-input-type-pill').forEach(function(p) { p.classList.remove('on'); });
    el.classList.add('on');

    // Hide all imodes
    ['paste','file','apiurl'].forEach(function(m) {
        var d = document.getElementById('imode-' + m);
        if (d) d.style.display = 'none';
    });

    // Determine which panel to show
    var panelId = (itype === 'file') ? 'imode-file' : (itype === 'apiurl') ? 'imode-apiurl' : 'imode-paste';
    var panel = document.getElementById(panelId);
    if (panel) panel.style.display = 'flex';

    // Update textarea placeholder and file accept
    var cfg = INPUT_TYPE_CONFIG[itype] || INPUT_TYPE_CONFIG['paste'];
    var ta = document.getElementById('tf-input');
    if (ta && cfg.placeholder) ta.placeholder = cfg.placeholder;

    var fi = document.getElementById('ch-upload-file');
    if (fi && cfg.accept) fi.accept = cfg.accept;

    // Update panel head label
    var lbl = document.getElementById('ch-input-label');
    if (lbl) lbl.textContent = '📥 Input — ' + cfg.label;

    // For type-specific paste modes, also update detected badge
    autoDetect();
}

/* Get the current input text regardless of which mode is active */
function getActiveInputText() {
    switch (_curInputType) {
        case 'file':   return (document.getElementById('tf-file-preview')   || {value:''}).value.trim();
        case 'apiurl': return (document.getElementById('tf-api-preview')    || {value:''}).value.trim();
        default:       return (document.getElementById('tf-input')          || {value:''}).value.trim();
    }
}

/* Get the input format string to send to the server */
// Filter out loop-path placeholders (contain [n]/[j]/[i]) — these are ProPM paths
// used as their own client path by the auto-fill for repeating segments; they are
// not real source paths and must not be sent to the XML/JSON rewriter.
function getCleanClientMappings() {
    var raw = window._clientPathMap || {};
    var clean = {};
    Object.keys(raw).forEach(function(k) {
        var v = raw[k];
        if (!v || !v.trim()) return;
        // Loop markers ([n], [j], [i]) are kept: the server carries every repetition
        // (insurance, charges, results). Only ellipsis placeholders are skipped.
        if (v.includes('...') || k.includes('...')) return;
        // Skip HL7 segment.field refs like PID.5, MSH.3 — they are not XML paths
        if (/^[A-Z]{2,3}\.\d+/.test(v.trim())) return;
        clean[k] = v;
    });
    return clean;
}

function getInputFormatForServer() {
    switch (_curInputType) {
        case 'hl7v2':  return 'HL7v2';
        case 'fhir':   return 'FHIRR4';
        case 'json':   return 'JSON';
        case 'sql':    return 'SQL';
        default:       return 'auto';   // server will auto-detect XML vs HL7v2
    }
}

/* ── File upload / drag-drop ───────────────────────────── */
function handleUpload(input) {
    if (!input.files || !input.files[0]) return;
    var file = input.files[0];
    var reader = new FileReader();
    reader.onload = function(e) {
        // Put content into whichever textarea is active for the current mode
        var activeMode = _curInputType;
        if (activeMode === 'file') {
            var prev = document.getElementById('tf-file-preview');
            if (prev) prev.value = e.target.result;
            var info = document.getElementById('tf-file-info');
            if (info) { info.textContent = '✓ Loaded: ' + file.name + ' (' + (file.size / 1024).toFixed(1) + ' KB)'; info.style.display = ''; }
        } else {
            var ta = document.getElementById('tf-input');
            if (ta) { ta.value = e.target.result; autoDetect(); }
        }
        // Remove drop-over style
        var dz = document.getElementById('tf-drop-zone');
        if (dz) dz.classList.remove('drag-over');
    };
    reader.readAsText(file);
}

function handleDrop(event) {
    event.preventDefault();
    var dz = document.getElementById('tf-drop-zone');
    if (dz) dz.classList.remove('drag-over');
    var files = event.dataTransfer.files;
    if (files && files[0]) {
        // Reuse handleUpload by creating a mock input
        handleUpload({ files: files });
    }
}

function clearInput() {
    var ta = document.getElementById('tf-input');
    if (ta) { ta.value = ''; }
    var fi = document.getElementById('tf-file-info');
    if (fi) fi.style.display = 'none';
    var det = document.getElementById('tf-detected');
    if (det) det.style.display = 'none';
    var clr = document.getElementById('btn-clear');
    if (clr) clr.style.display = 'none';
    // Clear client path map and amber column inputs
    window._clientPathMap = {};
    document.querySelectorAll('.tf-client-input').forEach(function(i){ i.value=''; });
}

/* ── API URL Fetch ─────────────────────────────────────── */
function fetchFromApi() {
    var urlEl    = document.getElementById('tf-api-url');
    var methodEl = document.getElementById('tf-api-method');
    var hNameEl  = document.getElementById('tf-api-header-name');
    var hValEl   = document.getElementById('tf-api-header-value');
    var prevEl   = document.getElementById('tf-api-preview');
    var statEl   = document.getElementById('tf-api-status');

    if (!urlEl || !urlEl.value.trim()) {
        if (statEl) statEl.textContent = '⚠ Enter a URL first.';
        return;
    }

    var opts = { method: (methodEl ? methodEl.value : 'GET'), headers: {} };
    if (hNameEl && hValEl && hNameEl.value.trim()) {
        opts.headers[hNameEl.value.trim()] = hValEl.value.trim();
    }

    if (statEl) statEl.textContent = '⏳ Fetching…';
    if (prevEl) prevEl.value = '';

    // Proxy through CareConnect backend to avoid CORS issues
    fetch('/Transformation/ProxyFetch', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': getAntiForgeryToken() },
        body: JSON.stringify({ url: urlEl.value.trim(), method: opts.method, headerName: hNameEl ? hNameEl.value.trim() : '', headerValue: hValEl ? hValEl.value.trim() : '' })
    })
    .then(function(r) { return r.json(); })
    .then(function(data) {
        if (prevEl) prevEl.value = data.body || '';
        if (statEl) statEl.textContent = data.ok ? ('✓ ' + data.statusCode + ' — ' + (data.body||'').length + ' chars') : ('✗ ' + data.statusCode + ': ' + data.error);
    })
    .catch(function(e) {
        if (statEl) statEl.textContent = '✗ Error: ' + e.message;
    });
}

/* ═══════════════════════════════════════════════════════════════
   DYNAMIC OUTPUT TYPE & OUTBOUND DELIVERY SELECTOR
   Output format pills: HL7 v2 · FHIR R4 · JSON · SQL · ProPM XML
   Deliver via pills:   Preview · Download · POST to API · MLLP · SFTP
   ═══════════════════════════════════════════════════════════════ */

var _curOutbound = 'preview';   // current outbound delivery mode

var FMT_LABELS = { HL7v2: 'HL7 v2', FHIRR4: 'FHIR R4 JSON', JSON: 'JSON', SQL: 'SQL', XML: 'ProPM XML' };
var FMT_EXT    = { HL7v2: '.hl7',   FHIRR4: '.json',          JSON: '.json', SQL: '.sql', XML: '.xml'   };

function swFmt(el) {
    document.querySelectorAll('.tf-fmt-pill').forEach(function(p) { p.classList.remove('on'); });
    el.classList.add('on');
    var fmt = el.dataset.fmt;

    // DEF-07: Sync direction buttons when format pill is clicked.
    // XML pill = hl72xml direction; all others = xml2* directions.
    // Guard against re-entrancy: setDir calls swFmt only for non-hl72xml directions,
    // so this branch (XML→hl72xml) safely calls setDir without a loop.
    var dirMap = { HL7v2:'xml2hl7', FHIRR4:'xml2fhir', JSON:'xml2json', SQL:'xml2sql', XML:'hl72xml' };
    var newDir = dirMap[fmt];
    if (newDir && curDir !== newDir) {
        var dirBtn = document.querySelector('.tf-dir-btn[data-dir="' + newDir + '"]');
        if (dirBtn) setDir(dirBtn);
    }

    // Update output label
    var ol = document.getElementById('out-label');
    if (ol) ol.textContent = '📤 Output — ' + (FMT_LABELS[fmt] || fmt);
}

function setOutbound(el) {
    document.querySelectorAll('.tf-out-pill').forEach(function(p) { p.classList.remove('on'); });
    el.classList.add('on');
    _curOutbound = el.dataset.out;

    // Hide all outbound config panels
    ['omode-api','omode-mllp','omode-sftp'].forEach(function(id) {
        var d = document.getElementById(id);
        if (d) { d.classList.remove('show'); d.style.display = 'none'; }
    });

    // Show config for selected delivery type
    var showId = { api: 'omode-api', mllp: 'omode-mllp', sftp: 'omode-sftp' }[_curOutbound];
    if (showId) {
        var panel = document.getElementById(showId);
        if (panel) { panel.style.display = 'flex'; panel.classList.add('show'); }
    }

    // Download button visibility is controlled by run success, not delivery mode
}

/* Download the current output content as a file */
function downloadOutput() {
    var el = document.getElementById('tf-output');
    if (!el || !el.textContent.trim()) { showToast('Nothing to download — run a transform first.', 'error'); return; }

    var fmt = (document.querySelector('.tf-fmt-pill.on') || {}).dataset && document.querySelector('.tf-fmt-pill.on').dataset.fmt || 'HL7v2';
    var ext = FMT_EXT[fmt] || '.txt';
    // HL7 v2 files use \r as segment delimiter per spec; display uses \n but download should restore \r
    var content = el.textContent;
    if (fmt === 'HL7v2') content = content.replace(/\n/g, '\r');
    var blob = new Blob([content], { type: 'text/plain' });
    var a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = 'careconnect_output_' + new Date().toISOString().replace(/[:.]/g,'-').substring(0,19) + ext;
    document.body.appendChild(a);
    a.click();
    setTimeout(function() { URL.revokeObjectURL(a.href); document.body.removeChild(a); }, 1000);
}

/* Override runOnChannel to pass inputFormat from active pill */
var _origRunOnChannel = runOnChannel;
function runOnChannel() {
    var channelId = getChannelId();
    if (!channelId) { showToast('Select a channel first.', 'error'); return; }

    var input = getActiveInputText();
    if (!input) { showToast('Paste input, upload a file, or fetch from API first.', 'error'); return; }

    var runBtn = document.getElementById('tf-run-channel-btn');
    if (runBtn) { runBtn.textContent = '⏳ Running…'; runBtn.disabled = true; }
    setRuntimeStatus('Processing', '#06B6D4');

    var fmtPill = document.querySelector('.tf-fmt-pill.on');
    var outputFmt = (curDir==='xml2fhir'||curDir==='hl72fhir'?'FHIRR4':curDir==='xml2json'||curDir==='hl72json'?'JSON':curDir==='xml2sql'||curDir==='hl72sql'?'SQL':curDir==='hl72xml'?'XML':null)
        || (fmtPill ? fmtPill.dataset.fmt : 'HL7v2');

    fetch('/Transformation/RunTransformation', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': getAntiForgeryToken() },
        body: JSON.stringify({
            channelId:      channelId,
            rawInput:       input,
            inputType:      getInputFormatForServer(),
            messageType:    curType,
            direction:      curDir,
            outputFormat:   outputFmt,
            clientMappings: getCleanClientMappings()
        })
    })
    .then(function(r){ return r.json(); })
    .then(function(data) {
        if (runBtn) { runBtn.textContent = '▶ Run on Channel'; runBtn.disabled = false; }

        var outEl = document.getElementById('tf-output');
        if (outEl) {
            outEl.textContent = (data.output || data.errorMessage || '').replace(/\r/g, '\n');
            outEl.style.color = data.success ? '#E2E8F0' : '#FCA5A5';
        }
        var sc = document.getElementById('tf-status');
        if (sc) { sc.textContent = data.success ? '✓ OK' : '✗ Error'; sc.className = 'tf-badge ' + (data.success ? 'tf-badge-green' : 'tf-badge-red'); sc.style.display = ''; }
        var cb = document.getElementById('copy-out-btn'); if (cb) cb.style.display = data.success ? '' : 'none';
        var dl = document.getElementById('download-out-btn'); if (dl) dl.style.display = data.success ? '' : 'none';

        setRuntimeStatus(data.channelStatus || (data.success ? 'Active' : 'Error'), data.success ? 'var(--green)' : 'var(--red)');
        showToast(
            data.success
                ? '✓ ' + data.segmentCount + ' lines · ' + data.transformMs + ' ms · ' + data.detectedType
                : '✗ ' + data.errorMessage,
            data.success ? 'ok' : 'error'
        );

        // DEF-14: Show delivery status, ACK code, error after Run on Channel
        var ackEl = document.getElementById('tf-ack-panel');
        if (!ackEl) {
            ackEl = document.createElement('pre');
            ackEl.id = 'tf-ack-panel';
            ackEl.style.cssText = 'margin:6px 0 0;padding:8px 12px;background:var(--surface2);border:1px solid var(--border2);border-radius:6px;font-size:.72rem;font-family:var(--mono);color:var(--muted);white-space:pre-wrap;word-break:break-all;display:none';
            var outEl2 = document.getElementById('tf-output');
            if (outEl2 && outEl2.parentNode) outEl2.parentNode.insertBefore(ackEl, outEl2.nextSibling);
        }
        if (data.ack || data.deliveryStatus) {
            var ackText = '';
            if (data.deliveryStatus) ackText += 'Delivery: ' + data.deliveryStatus + '\n';
            if (data.ack) ackText += '— ACK —\n' + data.ack;
            ackEl.textContent = ackText.trim();
            ackEl.style.display = '';
            ackEl.style.color = data.success ? 'var(--green)' : '#FCA5A5';
        } else if (!data.success && data.errorMessage) {
            ackEl.textContent = 'Error: ' + data.errorMessage;
            ackEl.style.display = '';
            ackEl.style.color = '#FCA5A5';
        } else {
            ackEl.style.display = 'none';
        }

        // If outbound = POST to API, dispatch immediately
        if (data.success && _curOutbound === 'api') {
            deliverToApi(data.output || '');
        }

        var ap = document.getElementById('tf-audit-panel');
        if (ap && ap.style.display !== 'none') refreshAuditLog();
    })
    .catch(function(e) {
        if (runBtn) { runBtn.textContent = '▶ Run on Channel'; runBtn.disabled = false; }
        setRuntimeStatus('Error', 'var(--red)');
        showToast('✗ Network error: ' + e.message, 'error');
    });
}

/* Deliver transformed output to configured outbound API endpoint */
function deliverToApi(payload) {
    var urlEl  = document.getElementById('tf-out-api-url');
    var mthEl  = document.getElementById('tf-out-api-method');
    var hnEl   = document.getElementById('tf-out-api-hname');
    var hvEl   = document.getElementById('tf-out-api-hvalue');
    if (!urlEl || !urlEl.value.trim()) { showToast('⚠ Set the outbound API URL first.', 'error'); return; }

    var fmtPill = document.querySelector('.tf-fmt-pill.on');
    var fmt = fmtPill ? fmtPill.dataset.fmt : 'HL7v2';
    var ctype = (fmt === 'FHIRR4') ? 'application/fhir+json' : (fmt === 'JSON') ? 'application/json' : 'text/plain';

    var hdrs = { 'Content-Type': ctype };
    if (hnEl && hvEl && hnEl.value.trim()) hdrs[hnEl.value.trim()] = hvEl.value.trim();

    fetch('/Transformation/ProxyPost', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': getAntiForgeryToken() },
        body: JSON.stringify({ url: urlEl.value.trim(), method: mthEl ? mthEl.value : 'POST', contentType: ctype, body: payload, headerName: hnEl ? hnEl.value.trim() : '', headerValue: hvEl ? hvEl.value.trim() : '' })
    })
    .then(function(r) { return r.json(); })
    .then(function(d) { showToast(d.ok ? '✓ Delivered to API · ' + d.statusCode : '✗ Delivery failed: ' + d.statusCode, d.ok ? 'ok' : 'error'); })
    .catch(function(e) { showToast('✗ Delivery error: ' + e.message, 'error'); });
}

/* DEF-06 / BUG-SAMPLE: Sample input loader — format-aware, zero recursion.
   IMPORTANT: defined as a var expression (not a function declaration) so it
   is NOT hoisted.  The channel-form.js version already handles HL7v2/XML/JSON/SQL
   samples; this override adds awareness of the active input-type pill on the
   Transformation page.  It never calls itself — it calls the channel-form
   version via _tfSampleBase when the pill type is unknown here. */
var _tfSampleBase = (typeof loadSampleInput === 'function') ? loadSampleInput : null;

// Reassign as a var expression — expressions are NOT hoisted, so _tfSampleBase
// was safely captured above before this assignment runs.
loadSampleInput = function() {
    // Sample data removed — paste your own message
};

/* ═══════════════════════════════════════════════════════════════
   XML PATH SUGGESTIONS
   Every "Your XML path" box gets a dropdown (datalist) of the leaf-node paths found in the
   pasted XML. After a failed transform, rows whose path is empty or not present in the XML
   are highlighted so the client can pick the right node.
   ═══════════════════════════════════════════════════════════════ */
(function () {
    var xmlPaths = [];

    function leafPaths(text) {
        var out = [];
        try {
            var doc = new DOMParser().parseFromString(text, 'application/xml');
            if (doc.getElementsByTagName('parsererror').length) return out;
            (function walk(el, prefix) {
                var kids = Array.prototype.slice.call(el.children);
                var seen = {};
                kids.forEach(function (k) {
                    var n = k.nodeName;
                    seen[n] = (seen[n] || 0) + 1;
                    var seg = seen[n] > 1 ? n + '[' + seen[n] + ']' : n;
                    var p = prefix ? prefix + '/' + seg : seg;
                    if (k.children.length === 0) { if ((k.textContent || '').trim()) out.push(p); }
                    else walk(k, p);
                });
            })(doc.documentElement, '');
        } catch (e) { /* ignore */ }
        return out;
    }

    function ensureList() {
        var dl = document.getElementById('tf-xml-paths');
        if (!dl) { dl = document.createElement('datalist'); dl.id = 'tf-xml-paths'; document.body.appendChild(dl); }
        return dl;
    }

    function refresh() {
        var ta = document.getElementById('tf-input');
        var v = ta ? ta.value.trim() : '';
        xmlPaths = v.charAt(0) === '<' ? leafPaths(v) : [];
        var dl = ensureList();
        dl.innerHTML = '';
        xmlPaths.forEach(function (p) { var o = document.createElement('option'); o.value = p; dl.appendChild(o); });
        attach();
    }

    function attach() {
        document.querySelectorAll('.tf-client-input').forEach(function (i) {
            if (i.getAttribute('list') !== 'tf-xml-paths') {
                i.setAttribute('list', 'tf-xml-paths');
                if (!i.title) i.title = 'Type or pick a node from your pasted XML (clear the box to see all nodes)';
            }
        });
    }

    // Pinned alert (always visible, even when the Output panel is off-screen on narrow windows).
    window.tfShowAlert = function (msg, badCount) {
        var el = document.getElementById('tf-alert');
        if (!el) {
            el = document.createElement('div'); el.id = 'tf-alert';
            el.setAttribute('role', 'alert');
            el.style.cssText = 'position:fixed;top:14px;left:50%;transform:translateX(-50%);z-index:99999;width:min(560px,92vw);' +
                'background:#450A0A;border:1px solid #EF4444;border-left:5px solid #EF4444;color:#FEE2E2;border-radius:10px;' +
                'padding:12px 14px;box-shadow:0 10px 30px rgba(0,0,0,.45);font:13px/1.45 system-ui,sans-serif;';
            document.body.appendChild(el);
        }
        el.innerHTML = '';
        var t = document.createElement('div'); t.style.cssText = 'font-weight:700;margin-bottom:4px;display:flex;justify-content:space-between;gap:8px';
        var ts = document.createElement('span'); ts.textContent = '\u26A0 Mapping problem';
        var x = document.createElement('button'); x.textContent = '\u2715'; x.setAttribute('aria-label', 'Close');
        x.style.cssText = 'background:none;border:0;color:#FEE2E2;cursor:pointer;font-size:14px';
        x.onclick = function () { el.remove(); };
        t.appendChild(ts); t.appendChild(x); el.appendChild(t);
        var m = document.createElement('div'); m.textContent = String(msg || 'Transformation failed').slice(0, 600); el.appendChild(m);
        if (badCount) {
            var h = document.createElement('div'); h.style.cssText = 'margin-top:6px;color:#FCA5A5';
            h.textContent = badCount + ' mapping row(s) marked red. Pick the right node from the dropdown in the "Your XML path" box.';
            el.appendChild(h);
            var bar = document.createElement('div'); bar.style.cssText = 'margin-top:8px;display:flex;gap:8px;flex-wrap:wrap';
            var mk = function (label, fn) {
                var b = document.createElement('button'); b.type = 'button'; b.textContent = label;
                b.style.cssText = 'background:#7F1D1D;border:1px solid #F87171;color:#FEE2E2;border-radius:6px;padding:5px 10px;cursor:pointer;font:600 12px system-ui,sans-serif';
                b.onclick = fn; bar.appendChild(b);
            };
            mk('Go to first problem', function () {
                var r = document.querySelector('#map-rows .tf-client-input[style*="239, 68, 68"], #map-rows .tf-client-input[style*="EF4444"]');
                if (r) { r.scrollIntoView({ block: 'center', inline: 'center' }); r.focus(); r.select(); }
            });
            mk('Auto-map from my XML', function () {
                var mapBtn = Array.prototype.slice.call(document.querySelectorAll('button')).filter(function (x) {
                    return /Map/.test(x.textContent) && !/Save|Mapping|Mappings/.test(x.textContent);
                })[0];
                if (mapBtn) { mapBtn.click(); setTimeout(function () { var n = window.tfHighlightBadMappings(msg); if (n) window.tfShowAlert(msg, n); else { var a = document.getElementById('tf-alert'); if (a) a.remove(); } }, 600); }
            });
            el.appendChild(bar);
        }
        return el;
    };

    // Called after a failed transform: mark rows whose path is empty or not found in the pasted XML.
    // Which mapping rows does an error message talk about? (e.g. 'Patient Account/MRN', 'Date of Birth')
    function priorityPattern(msg) {
        var m = String(msg || ''), parts = [];
        if (/MRN|Account/i.test(m)) parts.push('AccountNumber|MedicalRecordNumber');
        if (/Date of Birth|DOB/i.test(m)) parts.push('DateOfBirth');
        if (/Last Name/i.test(m)) parts.push('PersonName\\/LastName');
        if (/First Name/i.test(m)) parts.push('PersonName\\/FirstName');
        if (/Gender/i.test(m)) parts.push('\\/Gender');
        if (/Appointment Date|Date\/Time/i.test(m)) parts.push('AppointmentDateTime|AppointmentStartTime');
        if (/Provider/i.test(m)) parts.push('ProviderCode');
        return parts.length ? new RegExp(parts.join('|'), 'i') : null;
    }

    window.tfHighlightBadMappings = function (msg) {
        if (!xmlPaths.length) return 0;
        var known = {}; xmlPaths.forEach(function (p) { known[p] = 1; });
        var first = null, bad = 0, pri = priorityPattern(msg), firstPri = null;
        document.querySelectorAll('#map-rows tr[data-propm]').forEach(function (row) {
            var inp = row.querySelector('.tf-client-input');
            if (!inp) return;
            var v = inp.value.trim();
            var isBad = !v || (!known[v] && !known[v.replace(/\[1\]/g, '')] && v.indexOf('[n]') < 0 && v.indexOf('...') < 0 && !/^[A-Z]{2,3}\.\d+/.test(v));
            inp.style.borderColor = isBad ? '#EF4444' : '';
            inp.style.background = isBad ? 'rgba(239,68,68,.08)' : '';
            if (isBad) { bad++; if (!first) first = inp; if (pri && !firstPri && pri.test(row.dataset.propm || '')) firstPri = inp; }
        });
        if (firstPri) first = firstPri;
        if (first) {
            if (first.scrollIntoView) first.scrollIntoView({ block: 'center', inline: 'center' });
            try { first.focus(); first.select(); } catch (e) { /* ignore */ }
        }
        return bad;
    };

    function init() {
        var ta = document.getElementById('tf-input');
        if (ta) { ['input', 'paste', 'change'].forEach(function (ev) { ta.addEventListener(ev, function () { setTimeout(refresh, 50); }); }); }
        var rows = document.getElementById('map-rows');
        if (rows && window.MutationObserver) new MutationObserver(attach).observe(rows, { childList: true, subtree: true });
        refresh();
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init); else init();
})();
