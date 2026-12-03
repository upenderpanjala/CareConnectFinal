// CareConnect HL7 Test Lab — client-side logic
// Loaded as a static file so Razor never parses template literals or ${…}.

/* ═══════════════════════════════════════════════════════════════════════════
   STATE
═══════════════════════════════════════════════════════════════════════════ */
let totalMsgs     = window.CC_INIT_COUNT || 0;
let currentTx     = null;
let detailModal;
let selectedType  = null;
let selectedEvent = null;
const portMap     = window.CC_PORT_MAP || {};
const matrixState = {};
const allTx       = [];

/* ═══════════════════════════════════════════════════════════════════════════
   MESSAGE TYPE DEFINITIONS
═══════════════════════════════════════════════════════════════════════════ */
const MSG_TYPES = [
    { code:'ADT', label:'ADT', desc:'Patient Admin',       port:6661,
      events:[
        {event:'A01',label:'A01 — Admit',         desc:'Patient admitted to facility'},
        {event:'A04',label:'A04 — Register',      desc:'Patient registered (outpatient)'},
        {event:'A08',label:'A08 — Update Info',   desc:'Patient demographic update'},
        {event:'A03',label:'A03 — Discharge',     desc:'Patient discharged'},
        {event:'A11',label:'A11 — Cancel Admit',  desc:'Cancel patient admission'},
      ]},
    { code:'DFT', label:'DFT', desc:'Detailed Financial',  port:6662,
      events:[
        {event:'P03',label:'P03 — Post Charges',  desc:'Post detailed financial transaction'},
      ]},
    { code:'SIU', label:'SIU', desc:'Scheduling Info',     port:6663,
      events:[
        {event:'S12',label:'S12 — New Appt',      desc:'New appointment notification'},
        {event:'S14',label:'S14 — Modify Appt',   desc:'Appointment modification'},
        {event:'S15',label:'S15 — Cancel Appt',   desc:'Appointment cancellation'},
        {event:'S17',label:'S17 — Delete Appt',   desc:'Appointment deletion'},
      ]},
    { code:'MFN', label:'MFN', desc:'Master File Notif',   port:6664,
      events:[
        {event:'M02',label:'M02 — Staff Record',  desc:'Staff master file notification'},
        {event:'M05',label:'M05 — Location',      desc:'Patient location master file'},
      ]},
    { code:'ORM', label:'ORM', desc:'Order Message',       port:6665,
      events:[
        {event:'O01',label:'O01 — New Order',     desc:'General order message'},
      ]},
    { code:'ORU', label:'ORU', desc:'Observation Result',  port:6666,
      events:[
        {event:'R01',label:'R01 — Unsol Result',  desc:'Unsolicited observation result'},
      ]},
    { code:'BAR', label:'BAR', desc:'Add/Change Billing',  port:6667,
      events:[
        {event:'P01',label:'P01 — Add Billing',   desc:'Add patient billing account'},
        {event:'P02',label:'P02 — Purge Billing', desc:'Purge patient billing data'},
      ]},
    { code:'OML', label:'OML', desc:'Lab Order Message',   port:6668,
      events:[
        {event:'O21',label:'O21 — Lab Order',     desc:'General lab order'},
        {event:'O33',label:'O33 — Specimen',      desc:'Specimen shipment/receive'},
      ]},
];

/* ═══════════════════════════════════════════════════════════════════════════
   SAMPLE HL7 GENERATORS
═══════════════════════════════════════════════════════════════════════════ */
function ts() {
    var n = new Date();
    return '' + n.getFullYear() + pad(n.getMonth()+1) + pad(n.getDate())
              + pad(n.getHours()) + pad(n.getMinutes()) + pad(n.getSeconds());
}
function pad(x)  { return String(x).padStart(2,'0'); }
function rnd()   { return Math.floor(Math.random()*900000+100000); }
function mrn()   { return 'MRN' + (100000+Math.floor(Math.random()*899999)); }

function buildSample(typeCode, event) {
    var pid = mrn(), mid = 'MSG'+rnd(), t = ts(), sep = '\r';
    switch (typeCode + '^' + event) {
      case 'ADT^A01':
        return 'MSH|^~\\&|RCH_ADT|RCH|CareConnect|RCH|'+t+'||ADT^A01^ADT_A01|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'EVN|A01|'+t+'||REG_ADMIT|JSMITH^John^A^Dr^^^MD|'+t+sep+
               'PID|1||'+pid+'^^^RCH^MR||Smith^John^Michael^^||19850315|M||W|123 Maple St^^Albany^NY^12207^USA||5181234567|||S|||SSN123456789'+sep+
               'PV1|1|I|3N^301^A^RCH||||JDOE^Doe^Jane^M^Dr^^^MD^L^^^NPI|JSMITH^Smith^James^R^Dr^^^MD^L^^^NPI||MED||||7||IN|'+pid+'^^^RCH|BCBS8765432||||||||||||||||||RCH|||||'+t+sep+
               'DG1|1||I21.3^STEMI inferior wall^I10|STEMI inferior wall||A';
      case 'ADT^A04':
        return 'MSH|^~\\&|RCH_ADT|RCH|CareConnect|RCH|'+t+'||ADT^A04^ADT_A01|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'EVN|A04|'+t+sep+
               'PID|1||'+pid+'^^^RCH^MR||Johnson^Mary^A^^||19720620|F||W|456 Oak Ave^^Albany^NY^12208^USA||5182345678|||M|||SSN987654321'+sep+
               'PV1|1|O|CARD^C201^A^RCH||||JDOE^Doe^Jane^M^Dr^^^MD^L^^^NPI|||CARD';
      case 'ADT^A08':
        return 'MSH|^~\\&|RCH_ADT|RCH|CareConnect|RCH|'+t+'||ADT^A08^ADT_A01|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'EVN|A08|'+t+sep+
               'PID|1||'+pid+'^^^RCH^MR||Smith^John^Michael^^||19850315|M||W|789 Pine Rd^^Troy^NY^12180^USA||5183456789|||M|||SSN123456789'+sep+
               'PV1|1|I|3N^301^A^RCH';
      case 'ADT^A03':
        return 'MSH|^~\\&|RCH_ADT|RCH|CareConnect|RCH|'+t+'||ADT^A03^ADT_A09|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'EVN|A03|'+t+sep+
               'PID|1||'+pid+'^^^RCH^MR||Smith^John^Michael^^||19850315|M'+sep+
               'PV1|1|I|3N^301^A^RCH||||JDOE^Doe^Jane^M^Dr^^^MD^L^^^NPI|||MED||||||JDOE^Doe^Jane^M^Dr^^^MD||HOME|||||||||||||||||||20241115083000|'+t;
      case 'ADT^A11':
        return 'MSH|^~\\&|RCH_ADT|RCH|CareConnect|RCH|'+t+'||ADT^A11^ADT_A09|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'EVN|A11|'+t+'||A01CANCEL'+sep+
               'PID|1||'+pid+'^^^RCH^MR||Smith^John^Michael^^||19850315|M'+sep+
               'PV1|1|I|3N^301^A^RCH';
      case 'DFT^P03':
        return 'MSH|^~\\&|RCH_BILL|RCH|CareConnect|RCH|'+t+'||DFT^P03^DFT_P03|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'EVN|P03|'+t+sep+
               'PID|1||'+pid+'^^^RCH^MR||Smith^John^Michael^^||19850315|M'+sep+
               'PV1|1|I|3N^301^A^RCH'+sep+
               'FT1|1||'+t+'|'+t+'|CG||93010^12-lead EKG^CPT|1||325.00|USD'+sep+
               'FT1|2||'+t+'|'+t+'|CG||93458^Cardiac Catheterization^CPT|1||4850.00|USD'+sep+
               'FT1|3||'+t+'|'+t+'|CG||99232^Subsequent Hospital Care^CPT|1||285.00|USD';
      case 'SIU^S12':
        return 'MSH|^~\\&|RCH_SCH|RCH|CareConnect|RCH|'+t+'||SIU^S12^SIU_S12|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'SCH|APT'+rnd()+'|APT'+rnd()+'||||CARDFU^Cardiology Follow-up^L||60|MIN|^^^'+t+'^'+t+'^R'+sep+
               'PID|1||'+pid+'^^^RCH^MR||Smith^John^Michael^^||19850315|M'+sep+
               'AIG|1|A|JDOE^Doe^Jane^M^Dr^^^MD^L^^^NPI'+sep+
               'AIL|1|A|C201^Room C201^RCH||||'+t+'|60|MIN';
      case 'SIU^S14':
        return 'MSH|^~\\&|RCH_SCH|RCH|CareConnect|RCH|'+t+'||SIU^S14^SIU_S14|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'SCH|APT'+rnd()+'|APT'+rnd()+'||||CARDFU^Cardiology Follow-up - Modified^L||45|MIN|^^^'+t+'^'+t+'^R'+sep+
               'PID|1||'+pid+'^^^RCH^MR||Smith^John^Michael^^||19850315|M'+sep+
               'AIL|1|A|C202^Room C202^RCH||||'+t+'|45|MIN';
      case 'SIU^S15':
        return 'MSH|^~\\&|RCH_SCH|RCH|CareConnect|RCH|'+t+'||SIU^S15^SIU_S15|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'SCH|APT'+rnd()+'|APT'+rnd()+'||||CARDFU^Cardiology Follow-up - Cancelled^L'+sep+
               'PID|1||'+pid+'^^^RCH^MR||Smith^John^Michael^^||19850315|M';
      case 'SIU^S17':
        return 'MSH|^~\\&|RCH_SCH|RCH|CareConnect|RCH|'+t+'||SIU^S17^SIU_S17|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'SCH|APT'+rnd()+'|APT'+rnd()+'||||CARDFU^Cardiology Follow-up - Deleted^L'+sep+
               'PID|1||'+pid+'^^^RCH^MR||Smith^John^Michael^^||19850315|M';
      case 'MFN^M02':
        return 'MSH|^~\\&|RCH_MFN|RCH|CareConnect|RCH|'+t+'||MFN^M02^MFN_M02|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'MFI|STF||UPD|||AL'+sep+
               'MFE|MAD|'+t+'||1234567890|CWE'+sep+
               'STF|1234567890|1234567890^Doe^Jane^^^Dr^MD^^^NPI|Doe^Jane^Marie||P|19780520|F|||123 Hospital Dr^^Albany^NY^12208|5181112222|CARD^Cardiology^L';
      case 'MFN^M05':
        return 'MSH|^~\\&|RCH_MFN|RCH|CareConnect|RCH|'+t+'||MFN^M05^MFN_M05|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'MFI|LOC||UPD|||AL'+sep+
               'MFE|MAD|'+t+'||3N301|CWE'+sep+
               'LOC|3N301|301|HH^Hospital^HL70260|3N^Third Floor North^RCH|5181115555||RO^Routine^HL70461';
      case 'ORM^O01':
        return 'MSH|^~\\&|RCH_OE|RCH|CareConnect|RCH|'+t+'||ORM^O01^ORM_O01|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'PID|1||'+pid+'^^^RCH^MR||Smith^John^Michael^^||19850315|M'+sep+
               'PV1|1|I|3N^301^A^RCH'+sep+
               'ORC|NW|ORD'+rnd()+'||GRP'+rnd()+'||||'+t+'|||JDOE^Doe^Jane^M^Dr^^^MD^L^^^NPI'+sep+
               'OBR|1|ORD'+rnd()+'||85025^CBC with Differential^CPT|||'+t+'|||||||||JDOE^Doe^Jane^M^Dr^^^MD^L^^^NPI||||||||STAT';
      case 'ORU^R01':
        return 'MSH|^~\\&|RCH_LAB|RCH|CareConnect|RCH|'+t+'||ORU^R01^ORU_R01|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'PID|1||'+pid+'^^^RCH^MR||Smith^John^Michael^^||19850315|M'+sep+
               'OBR|1|ORD'+rnd()+'|LAB'+rnd()+'|49765-1^Troponin I.cardiac^LN|||'+t+sep+
               'OBX|1|NM|49765-1^Troponin I.cardiac^LN||4.82|ng/mL|<0.04|HH|||F|||'+t+sep+
               'OBX|2|NM|718-7^Hemoglobin^LN||8.4|g/dL|13.5-17.5|L|||F|||'+t+sep+
               'NTE|1||CRITICAL VALUE - Physician notified at 10:30';
      case 'BAR^P01':
        return 'MSH|^~\\&|RCH_BILL|RCH|CareConnect|RCH|'+t+'||BAR^P01^BAR_P01|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'EVN|P01|'+t+sep+
               'PID|1||'+pid+'^^^RCH^MR||Smith^John^Michael^^||19850315|M||W|123 Maple St^^Albany^NY^12207^USA||5181234567||||S|||SSN123456789'+sep+
               'PV1|1|I|3N^301^A^RCH||||JDOE^Doe^Jane^M^Dr^^^MD^L^^^NPI|JSMITH^Smith^James^R^Dr^^^MD^L^^^NPI||MED||||7||BCBS001^Blue Cross Blue Shield'+sep+
               'DG1|1||I21.3^STEMI inferior wall^I10|STEMI inferior wall||A';
      case 'BAR^P02':
        return 'MSH|^~\\&|RCH_BILL|RCH|CareConnect|RCH|'+t+'||BAR^P02^BAR_P02|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'EVN|P02|'+t+sep+
               'PID|1||'+pid+'^^^RCH^MR||Smith^John^Michael^^||19850315|M'+sep+
               'PV1|1|I|3N^301^A^RCH';
      case 'OML^O21':
        return 'MSH|^~\\&|LIS|RCH|CareConnect|RCH|'+t+'||OML^O21^OML_O21|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'PID|1||'+pid+'^^^RCH^MR||Smith^John^Michael^^||19850315|M'+sep+
               'PV1|1|I|3N^301^A^RCH'+sep+
               'ORC|NW|LABORD'+rnd()+'^LIS|||CM||^^^'+t+'^^STAT||'+t+'|||JDOE^Doe^Jane^M^Dr^^^MD^L^^^NPI'+sep+
               'OBR|1|LABORD'+rnd()+'^LIS||49765-1^Troponin I.cardiac^LN|||'+t+'||||||Chest pain rule-out MI||JDOE^Doe^Jane^M^Dr^^^MD^L^^^NPI||||||||STAT'+sep+
               'SPM|1|SPEC'+rnd()+'||119297000^Blood Specimen^SCT|||'+t;
      case 'OML^O33':
        return 'MSH|^~\\&|LIS|RCH|CareConnect|RCH|'+t+'||OML^O33^OML_O33|'+mid+'|P|2.5.1|||AL|NE|USA'+sep+
               'PID|1||'+pid+'^^^RCH^MR||Smith^John^Michael^^||19850315|M'+sep+
               'ORC|NW|LABORD'+rnd()+'^LIS||GRP'+rnd()+'||||'+t+sep+
               'OBR|1|LABORD'+rnd()+'^LIS||85025^CBC with Differential^CPT|||'+t+sep+
               'SPM|1|SPEC'+rnd()+'||119297000^Blood Specimen^SCT|||'+t+sep+
               'SAC|TUBE'+rnd()+'|||SPEC'+rnd();
      default:
        return 'MSH|^~\\&|SENDER|RCH|CareConnect|RCH|'+t+'||'+typeCode+'^'+event+'|'+mid+'|P|2.5.1\rPID|1||'+pid+'^^^RCH^MR||Test^Patient^^||20000101|M';
    }
}

/* ═══════════════════════════════════════════════════════════════════════════
   TAB SWITCHING
═══════════════════════════════════════════════════════════════════════════ */
window.switchTab = function (name) {
    document.querySelectorAll('.cc-tab').forEach(function(t){ t.classList.remove('active'); });
    document.querySelectorAll('.cc-pane').forEach(function(p){ p.classList.remove('active'); });
    document.querySelector('[onclick="switchTab(\''+name+'\')"]').classList.add('active');
    document.getElementById('pane-'+name).classList.add('active');
    if (name === 'outbound') renderOutboundTable();
    if (name === 'matrix')   renderMatrixTable();
    if (name === 'send')     buildMsgTypeGrid();  // Bug 17 fix: re-build when pane becomes visible
};

/* ═══════════════════════════════════════════════════════════════════════════
   BOOT
═══════════════════════════════════════════════════════════════════════════ */
document.addEventListener('DOMContentLoaded', function() {
    detailModal = new bootstrap.Modal(document.getElementById('detailModal'));
    updateLogCount();
    startSignalR();
    buildMsgTypeGrid();

    // init matrix keys
    MSG_TYPES.forEach(function(mt){
        mt.events.forEach(function(ev){
            matrixState[mt.code+'^'+ev.event] = {inbound:null,ack:null,transform:null,outbound:null,latency:null,error:''};
        });
    });
    renderMatrixTable();
});

/* ═══════════════════════════════════════════════════════════════════════════
   HELPERS
═══════════════════════════════════════════════════════════════════════════ */
function showToast(msg, kind) {
    var t = document.getElementById('toast');
    t.textContent = msg;
    t.className = 'show' + (kind ? ' toast-'+kind : '');
    setTimeout(function(){ t.className=''; }, 2500);
}

function esc(s) {
    if (!s) return '';
    return String(s).replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;');
}

function prettyJSON(s) {
    if (!s) return '(no output)';
    try { return JSON.stringify(JSON.parse(s),null,2); } catch(e){ return s; }
}

function updateLogCount() {
    document.getElementById('logCount').textContent   = 'showing '+totalMsgs;
    document.getElementById('msgCounter').textContent = totalMsgs+' message'+(totalMsgs!==1?'s':'');
}

function delay(ms){ return new Promise(function(r){ setTimeout(r,ms); }); }

/* ═══════════════════════════════════════════════════════════════════════════
   STAT CARDS
═══════════════════════════════════════════════════════════════════════════ */
function updateStatCard(port, ok, fail, latMs) {
    var total = ok+fail;
    var totalEl = document.getElementById('total-'+port);
    if (!totalEl) return;
    totalEl.textContent = total;
    document.getElementById('ok-'+port).textContent   = ok;
    document.getElementById('fail-'+port).textContent = fail;
    var avgEl = document.getElementById('lat-'+port);
    if (avgEl) avgEl.textContent = latMs;
    var card = document.getElementById('statCard-port-'+port);
    if (card){ card.classList.remove('card-new'); void card.offsetWidth; card.classList.add('card-new'); }
}

/* ═══════════════════════════════════════════════════════════════════════════
   LOG TABLE
═══════════════════════════════════════════════════════════════════════════ */
function prependRow(tx) {
    totalMsgs++;
    updateLogCount();
    allTx.unshift(tx);
    if (allTx.length>500) allTx.pop();

    var tbody = document.getElementById('logBody');
    var tr    = document.createElement('tr');
    tr.className = (tx.success?'row-ok':'row-fail')+' row-new';
    tr.onclick   = function(){ showDetail(tx); };
    tr.innerHTML =
        '<td style="font-family:monospace;color:var(--cc-muted)">'+esc(tx.receivedAt)+'</td>'+
        '<td>'+esc(tx.channelName)+'</td>'+
        '<td style="color:var(--cc-blue)">'+tx.port+'</td>'+
        '<td style="font-weight:600">'+esc(tx.messageType)+'</td>'+
        '<td style="font-family:monospace">'+esc(tx.patientMRN)+'</td>'+
        '<td style="color:var(--cc-muted)">'+esc(tx.sendingFacility)+'</td>'+
        '<td style="text-align:center">'+(tx.success?'<span class="badge-ok">OK</span>':'<span class="badge-fail">FAIL</span>')+'</td>'+
        '<td style="text-align:right;color:var(--cc-yellow)">'+tx.latencyMs+'</td>';
    tbody.prepend(tr);
    while (tbody.rows.length>500) tbody.deleteRow(tbody.rows.length-1);
}

/* ═══════════════════════════════════════════════════════════════════════════
   DETAIL MODAL
═══════════════════════════════════════════════════════════════════════════ */
window.showDetail = function(tx) {
    currentTx = tx;
    document.getElementById('modalTitle').textContent   = 'Transaction '+tx.id;
    document.getElementById('modalBadge').innerHTML     = tx.success
        ? '<span class="badge-ok"><i class="bi bi-check2-circle"></i> OK</span>'
        : '<span class="badge-fail"><i class="bi bi-x-circle"></i> FAIL</span>';
    document.getElementById('modalMeta').textContent    = tx.receivedAt;
    document.getElementById('dChannel').textContent     = tx.channelName      || '—';
    document.getElementById('dPort').textContent        = tx.port             || '—';
    document.getElementById('dMsgType').textContent     = tx.messageType      || '—';
    document.getElementById('dMRN').textContent         = tx.patientMRN       || '—';
    document.getElementById('dFacility').textContent    = tx.sendingFacility  || '—';
    document.getElementById('dLatency').textContent     = tx.latencyMs+' ms';
    document.getElementById('dError').textContent       = tx.errorMessage     || '—';
    document.getElementById('dRawHL7').textContent      = tx.rawHL7           || '(empty)';
    document.getElementById('dTransformed').textContent = prettyJSON(tx.transformedOut);
    document.getElementById('dAck').textContent         = tx.ackSent          || '(none)';
    detailModal.show();
};

window.copyDetail = function(which) {
    if (!currentTx) return;
    var text = which==='raw' ? currentTx.rawHL7 : currentTx.transformedOut;
    navigator.clipboard.writeText(text||'').then(function(){ showToast('Copied to clipboard','ok'); });
};

/* ═══════════════════════════════════════════════════════════════════════════
   CLEAR LOG
═══════════════════════════════════════════════════════════════════════════ */
window.clearLog = function() {
    if (!confirm('Clear all transactions from the live log?')) return;
    fetch('/test/clear',{method:'POST'}).then(function(){
        document.getElementById('logBody').innerHTML='';
        totalMsgs=0; allTx.length=0; updateLogCount();
        showToast('Log cleared','ok');
    }).catch(function(){ showToast('Could not clear — check permissions','fail'); });
};

/* ═══════════════════════════════════════════════════════════════════════════
   SEND TAB — Message Type Grid
═══════════════════════════════════════════════════════════════════════════ */
function buildMsgTypeGrid() {
    var grid = document.getElementById('msgTypeGrid');
    if (!grid) return;
    grid.innerHTML='';
    MSG_TYPES.forEach(function(mt){
        var btn = document.createElement('button');
        btn.className = 'msg-type-btn';
        btn.id = 'msgbtn-'+mt.code;
        btn.innerHTML = '<span class="mtype">'+esc(mt.label)+'</span><span class="mdesc">'+esc(mt.desc)+'</span>';
        btn.onclick = function(){ selectMsgType(mt.code); };
        grid.appendChild(btn);
    });
}

function selectMsgType(code) {
    selectedType=code; selectedEvent=null;
    document.querySelectorAll('.msg-type-btn').forEach(function(b){ b.classList.remove('active'); });
    var btn = document.getElementById('msgbtn-'+code);
    if (btn) btn.classList.add('active');

    var mt = MSG_TYPES.find(function(m){ return m.code===code; });
    if (!mt) return;
    document.getElementById('targetPort').value = mt.port;

    var chips = document.getElementById('eventChips');
    chips.innerHTML='';
    mt.events.forEach(function(ev){
        var chip = document.createElement('button');
        chip.className='event-chip';
        chip.id='evchip-'+ev.event;
        chip.title=ev.desc;
        chip.textContent=ev.label;
        chip.onclick=function(){ selectEvent(code,ev.event); };
        chips.appendChild(chip);
    });
    if (mt.events.length) selectEvent(code, mt.events[0].event);
}

function selectEvent(typeCode, event) {
    selectedEvent=event;
    document.querySelectorAll('.event-chip').forEach(function(c){ c.classList.remove('active'); });
    var chip = document.getElementById('evchip-'+event);
    if (chip) chip.classList.add('active');

    var sample = buildSample(typeCode, event);
    document.getElementById('hl7Payload').value = sample;
    document.getElementById('payloadType').textContent = typeCode+'^'+event;
    document.getElementById('btnSend').innerHTML = '<i class="bi bi-play-fill"></i> Send '+typeCode+'^'+event;
}

window.loadSample = function() {
    if (!selectedType||!selectedEvent){ showToast('Select a message type first','fail'); return; }
    document.getElementById('hl7Payload').value = buildSample(selectedType,selectedEvent);
};
window.clearPayload = function(){ document.getElementById('hl7Payload').value=''; };
window.copyPayload  = function(){
    var v = document.getElementById('hl7Payload').value;
    navigator.clipboard.writeText(v).then(function(){ showToast('Copied','ok'); });
};

/* ═══════════════════════════════════════════════════════════════════════════
   SEND TAB — doSend
═══════════════════════════════════════════════════════════════════════════ */
window.doSend = function() {
    var hl7  = document.getElementById('hl7Payload').value.trim();
    var port = parseInt(document.getElementById('targetPort').value,10);
    if (!hl7)  { showToast('Payload is empty','fail'); return; }
    if (!port) { showToast('Select a target port','fail'); return; }

    var btn = document.getElementById('btnSend');
    btn.disabled=true;
    btn.innerHTML='<span class="spin"></span> Sending…';
    setResultPending();

    fetch('/test/send',{
        method:'POST',
        headers:{'Content-Type':'application/json'},
        body:JSON.stringify({port:port,hl7:hl7})
    })
    .then(function(r){ return r.json(); })
    .then(function(data){
        showSendResult(data);
    })
    .catch(function(err){
        showSendResult({success:false,error:err.message,latencyMs:0,ack:''});
    })
    .finally(function(){
        btn.disabled=false;
        var lbl = (selectedType&&selectedEvent) ? selectedType+'^'+selectedEvent : 'HL7';
        btn.innerHTML='<i class="bi bi-play-fill"></i> Send '+lbl;
    });
};

function setResultPending() {
    document.getElementById('sendResultArea').innerHTML=
        '<div style="color:var(--cc-yellow);font-size:.8rem"><span class="spin"></span> Sending…</div>';
    document.getElementById('ackBox').textContent='(waiting…)';
    document.getElementById('transformBox').textContent='(waiting for SignalR push…)';
}

function showSendResult(data) {
    var ok    = data.success;
    var ackOk = data.ack && data.ack.includes('MSA|AA');
    var ackAE = data.ack && data.ack.includes('MSA|AE');
    var area  = document.getElementById('sendResultArea');

    area.innerHTML =
        '<div class="result-strip '+(ok?'ok':'fail')+'">' +
        '<div style="font-weight:600;margin-bottom:.4rem">' +
            (ok ? '<i class="bi bi-check2-circle" style="color:var(--cc-green)"></i> Delivered to port '+data.port
                : '<i class="bi bi-x-circle" style="color:var(--cc-red)"></i> Failed') +
        '</div>' +
        '<div>' +
            '<span class="result-step"><i class="bi bi-arrow-right-circle '+(ok?'step-ok':'step-fail')+'"></i> '+(ok?'Inbound accepted':'Inbound rejected')+'</span>' +
            '<span class="result-step"><i class="bi bi-'+(ackOk?'check2':ackAE?'x':'dash')+'-circle '+(ackOk?'step-ok':ackAE?'step-fail':'step-pend')+'"></i> ACK '+(ackOk?'AA':ackAE?'AE':'—')+'</span>' +
        '</div>' +
        (data.latencyMs?'<div style="color:var(--cc-muted);font-size:.72rem;margin-top:.3rem"><i class="bi bi-clock"></i> '+data.latencyMs+' ms</div>':'')+
        (data.error?'<div style="color:var(--cc-red);font-size:.72rem;margin-top:.3rem">'+esc(data.error)+'</div>':'')+
        '</div>';

    document.getElementById('ackBox').textContent = data.ack || '(no ACK — worker may not be running on this port)';

    if (ok) {
        showToast('Sent to :'+data.port+(ackOk?' — ACK AA ✓':''),'ok');
        document.getElementById('transformBox').textContent='Waiting for SignalR push (transform output will appear in a moment)…';
        setTimeout(fillTransformFromLatest, 2500);
        // Bug 16 fix: clear "Waiting…" spinner after 8s if no SignalR event arrived
        setTimeout(function(){
            var box=document.getElementById('transformBox');
            if(box&&box.textContent.startsWith('Waiting'))
                box.textContent='(no transform output received — check that the channel listener is active on port '+data.port+')';
        }, 8000);
    } else {
        showToast('Send failed: '+(data.error||'unknown error'),'fail');
        document.getElementById('transformBox').textContent='(message was not processed)';
    }
}

function fillTransformFromLatest() {
    if (!allTx.length) return;
    var tx = allTx[0];
    if (tx&&tx.transformedOut) {
        var box = document.getElementById('transformBox');
        if (box) box.textContent = prettyJSON(tx.transformedOut);
    }
}

/* ═══════════════════════════════════════════════════════════════════════════
   TEST MATRIX
═══════════════════════════════════════════════════════════════════════════ */
function renderMatrixTable() {
    var tbody = document.getElementById('matrixBody');
    if (!tbody) return;
    tbody.innerHTML='';

    MSG_TYPES.forEach(function(mt){
        mt.events.forEach(function(ev){
            var key = mt.code+'^'+ev.event;
            var st  = matrixState[key]||{};
            var tr  = document.createElement('tr');
            tr.id   = 'mrow-'+mt.code+'-'+ev.event;

            function cell(val){
                if (val===null||val===undefined) return '<td class="cell-pend">—</td>';
                return val ? '<td class="cell-ok"><i class="bi bi-check2-circle"></i></td>'
                           : '<td class="cell-fail"><i class="bi bi-x-circle"></i></td>';
            }

            tr.innerHTML =
                '<td style="text-align:left"><strong>'+esc(mt.code)+'</strong> <span style="color:var(--cc-muted);font-size:.72rem">'+esc(mt.desc)+'</span></td>'+
                '<td style="font-family:monospace;font-size:.78rem;color:var(--cc-purple)">'+esc(ev.event)+'</td>'+
                '<td style="color:var(--cc-blue)">'+mt.port+'</td>'+
                cell(st.inbound)+
                cell(st.ack)+
                cell(st.transform)+
                cell(st.outbound)+
                '<td style="color:var(--cc-yellow);font-size:.74rem">'+(st.latency!=null?st.latency+' ms':'—')+'</td>'+
                '<td style="text-align:left;max-width:200px;font-size:.72rem;color:'+(st.error?'var(--cc-red)':'var(--cc-muted)')+'">'+
                    esc(st.error||(st.inbound===null?'Not tested':st.inbound?'OK':'Failed'))+
                '</td>'+
                '<td><button class="send-btn" onclick="runSingleTest(\''+mt.code+'\',\''+ev.event+'\','+mt.port+')"><i class="bi bi-play"></i></button></td>';
            tbody.appendChild(tr);
        });
    });
}

window.runSingleTest = function(typeCode, event, port) {
    var key = typeCode+'^'+event;
    var hl7 = buildSample(typeCode,event);
    updateMatrixRow(key,{inbound:null,ack:null,transform:null,outbound:null,latency:null,error:'Running…'});
    renderMatrixTable();

    return fetch('/test/send',{
        method:'POST',
        headers:{'Content-Type':'application/json'},
        body:JSON.stringify({port:port,hl7:hl7})
    })
    .then(function(r){ return r.json(); })
    .then(function(data){
        var ackOk = data.ack && data.ack.includes('MSA|AA');
        updateMatrixRow(key,{
            inbound:  data.success,
            ack:      ackOk ? true : (data.ack?false:null),
            transform:data.success ? null : false,
            outbound: null,
            latency:  data.latencyMs,
            error:    data.error||(data.success?'':'No response from port')
        });
        return delay(1500);
    })
    .then(function(){
        // See if SignalR delivered the processed result
        var tx = allTx.find(function(t){ return t.messageType&&t.messageType.startsWith(typeCode+'^'+event); });
        if (tx) {
            updateMatrixRow(key,{
                inbound:  true,
                ack:      !!(tx.ackSent&&tx.ackSent.includes('MSA|AA')),
                transform:!!(tx.transformedOut&&tx.transformedOut.length>10),
                outbound: tx.success,
                latency:  tx.latencyMs||(matrixState[key]||{}).latency,
                error:    tx.errorMessage||''
            });
        }
        renderMatrixTable();
    })
    .catch(function(err){
        updateMatrixRow(key,{inbound:false,ack:null,transform:null,outbound:null,latency:null,error:err.message});
        renderMatrixTable();
    });
};

window.runAllTests = function() {
    var prog = document.getElementById('matrixProgress');
    prog.style.display='block';
    var all = [];
    MSG_TYPES.forEach(function(mt){ mt.events.forEach(function(ev){ all.push({code:mt.code,event:ev.event,port:mt.port}); }); });

    var idx = 0;
    function next() {
        if (idx>=all.length) {
            document.getElementById('progressBar').style.width='100%';
            document.getElementById('progressText').textContent='All '+all.length+' tests complete.';
            setTimeout(function(){ prog.style.display='none'; },3000);
            renderMatrixTable();
            return;
        }
        var item = all[idx];
        idx++;
        document.getElementById('progressText').textContent='Testing '+item.code+'^'+item.event+' ('+idx+'/'+all.length+')…';
        document.getElementById('progressBar').style.width=Math.round(((idx-1)/all.length)*100)+'%';
        window.runSingleTest(item.code,item.event,item.port).then(function(){
            setTimeout(next,300);
        });
    }
    next();
};

window.resetMatrix = function() {
    Object.keys(matrixState).forEach(function(k){
        matrixState[k]={inbound:null,ack:null,transform:null,outbound:null,latency:null,error:''};
    });
    renderMatrixTable();
};

function updateMatrixRow(key,values) {
    if (!matrixState[key]) matrixState[key]={};
    Object.assign(matrixState[key],values);
}

/* ═══════════════════════════════════════════════════════════════════════════
   OUTBOUND RESULTS TAB
═══════════════════════════════════════════════════════════════════════════ */
window.filterOutbound = function(){ renderOutboundTable(); };

function renderOutboundTable() {
    var tbody   = document.getElementById('outboundBody');
    if (!tbody) return;
    var fType   = (document.getElementById('filterType')  ||{}).value||'';
    var fStatus = (document.getElementById('filterStatus')||{}).value||'';

    var filtered = allTx.filter(function(tx){
        if (fType   && !tx.messageType.includes(fType))  return false;
        if (fStatus==='ok'   && !tx.success)              return false;
        if (fStatus==='fail' &&  tx.success)              return false;
        return true;
    });

    tbody.innerHTML='';
    filtered.slice(0,200).forEach(function(tx){
        var tr = document.createElement('tr');
        tr.style.cursor='pointer';
        tr.onclick=function(){ showOutboundDetail(tx); };
        tr.innerHTML=
            '<td style="border-bottom:1px solid var(--cc-border);padding:.3rem .6rem;font-family:monospace;color:var(--cc-muted);font-size:.74rem">'+esc(tx.receivedAt)+'</td>'+
            '<td style="border-bottom:1px solid var(--cc-border);padding:.3rem .6rem;font-weight:600;font-size:.78rem">'+esc(tx.messageType)+'</td>'+
            '<td style="border-bottom:1px solid var(--cc-border);padding:.3rem .6rem;text-align:center">'+
                (tx.success?'<span class="badge-ok">OK</span>':'<span class="badge-fail">FAIL</span>')+
            '</td>'+
            '<td style="border-bottom:1px solid var(--cc-border);padding:.3rem .6rem;text-align:right;color:var(--cc-yellow);font-size:.74rem">'+tx.latencyMs+'</td>';
        tbody.appendChild(tr);
    });
    if (!filtered.length) {
        tbody.innerHTML='<tr><td colspan="4" style="text-align:center;color:var(--cc-muted);padding:.8rem;font-size:.78rem">No transactions match the filter</td></tr>';
    }
}

function showOutboundDetail(tx) {
    var body   = document.getElementById('outboundDetailBody');
    var ackOk  = tx.ackSent&&tx.ackSent.includes('MSA|AA');
    var hasOut = tx.transformedOut&&tx.transformedOut.length>5;

    body.innerHTML=
        '<div class="row g-2 mb-2">'+
            '<div class="col-6"><div class="cc-label">Message Type</div><div style="font-weight:700;color:var(--cc-purple)">'+esc(tx.messageType)+'</div></div>'+
            '<div class="col-3"><div class="cc-label">Status</div>'+(tx.success?'<span class="badge-ok">OK</span>':'<span class="badge-fail">FAIL</span>')+'</div>'+
            '<div class="col-3"><div class="cc-label">Latency</div><span style="color:var(--cc-yellow)">'+tx.latencyMs+' ms</span></div>'+
        '</div>'+
        '<div class="row g-2 mb-2">'+
            '<div class="col-6"><div class="cc-label">Channel</div>'+esc(tx.channelName||'—')+'</div>'+
            '<div class="col-3"><div class="cc-label">Port</div><span style="color:var(--cc-blue)">'+tx.port+'</span></div>'+
            '<div class="col-3"><div class="cc-label">MRN</div><code>'+esc(tx.patientMRN||'—')+'</code></div>'+
        '</div>'+
        '<div class="d-flex gap-2 mb-2 flex-wrap">'+
            '<span class="result-step"><i class="bi bi-arrow-down-circle step-ok"></i> Inbound received</span>'+
            '<span class="result-step"><i class="bi bi-'+(ackOk?'check2':'x')+'-circle '+(ackOk?'step-ok':'step-fail')+'"></i> ACK '+(ackOk?'AA ✓':'AE ✗')+'</span>'+
            '<span class="result-step"><i class="bi bi-'+(hasOut?'check2':'x')+'-circle '+(hasOut?'step-ok':'step-fail')+'"></i> Transform '+(hasOut?'OK':'No output')+'</span>'+
            '<span class="result-step"><i class="bi bi-'+(tx.success?'check2':'x')+'-circle '+(tx.success?'step-ok':'step-fail')+'"></i> Outbound '+(tx.success?'delivered':'failed')+'</span>'+
        '</div>'+
        (tx.errorMessage?'<div style="color:var(--cc-red);font-size:.78rem;margin-bottom:.5rem"><i class="bi bi-exclamation-triangle-fill"></i> '+esc(tx.errorMessage)+'</div>':'')+
        '<div class="row g-2">'+
            '<div class="col-md-6">'+
                '<div class="cc-label"><i class="bi bi-arrow-down-circle" style="color:var(--cc-blue)"></i> Raw HL7 Inbound</div>'+
                '<div class="code-box" style="max-height:200px">'+esc(tx.rawHL7||'(empty)')+'</div>'+
            '</div>'+
            '<div class="col-md-6">'+
                '<div class="cc-label"><i class="bi bi-arrow-up-circle" style="color:var(--cc-green)"></i> Transformed Output (FHIR R4)</div>'+
                '<div class="code-box" style="max-height:200px">'+esc(prettyJSON(tx.transformedOut))+'</div>'+
            '</div>'+
        '</div>'+
        '<div class="mt-2">'+
            '<div class="cc-label"><i class="bi bi-reply" style="color:var(--cc-yellow)"></i> ACK Sent</div>'+
            '<div class="code-box" style="max-height:100px">'+esc(tx.ackSent||'(none)')+'</div>'+
        '</div>';
}

/* ═══════════════════════════════════════════════════════════════════════════
   SIGNALR
═══════════════════════════════════════════════════════════════════════════ */
function setStatus(text,color,dotColor) {
    document.getElementById('connStatus').textContent  = text;
    document.getElementById('connStatus').style.color  = color;
    document.getElementById('liveDot').style.background= dotColor;
    document.getElementById('liveDot').style.boxShadow = '0 0 6px '+dotColor;
}

var connection = new signalR.HubConnectionBuilder()
    .withUrl('/testhub')
    .withAutomaticReconnect()
    .build();

connection.on('NewTransaction', function(tx) {
    prependRow(tx);

    var p = portMap[tx.port]||{total:0,ok:0,fail:0,lat:0};
    if (tx.success) p.ok++; else p.fail++;
    p.total=p.ok+p.fail;
    p.lat = p.total>1 ? Math.round(((p.lat*(p.total-1))+tx.latencyMs)/p.total*10)/10 : tx.latencyMs;
    portMap[tx.port]=p;
    updateStatCard(tx.port,p.ok,p.fail,p.lat);

    // Update Send tab transform box
    var sendPane = document.getElementById('pane-send');
    if (sendPane&&sendPane.classList.contains('active')&&tx.transformedOut) {
        var box = document.getElementById('transformBox');
        if (box&&(box.textContent.startsWith('Waiting')||box.textContent==='(will appear after message is processed)')) {
            box.textContent=prettyJSON(tx.transformedOut);
        }
    }

    // Re-render outbound tab if visible
    var outPane = document.getElementById('pane-outbound');
    if (outPane&&outPane.classList.contains('active')) renderOutboundTable();

    // Update matrix if matching pending row
    if (tx.messageType) {
        var key = tx.messageType;
        var ms  = matrixState[key];
        if (ms&&ms.inbound===true&&ms.transform===null) {
            ms.transform = !!(tx.transformedOut&&tx.transformedOut.length>10);
            ms.outbound  = tx.success;
            if (tx.latencyMs) ms.latency = tx.latencyMs;
            if (tx.errorMessage) ms.error = tx.errorMessage;
            var matrixPane = document.getElementById('pane-matrix');
            if (matrixPane&&matrixPane.classList.contains('active')) renderMatrixTable();
        }
    }
});

connection.onreconnecting(function(){ setStatus('Reconnecting…','var(--cc-yellow)','var(--cc-yellow)'); });
connection.onreconnected(function(){  setStatus('Live','var(--cc-green)','var(--cc-green)');   });
connection.onclose(function(){        setStatus('Disconnected','var(--cc-red)','var(--cc-red)');  });

function startSignalR() {
    connection.start()
        .then(function(){ setStatus('Live','var(--cc-green)','var(--cc-green)'); })
        .catch(function(err){
            console.error('SignalR failed:',err);
            setStatus('SignalR unavailable','var(--cc-yellow)','var(--cc-yellow)');
            setTimeout(startSignalR,5000);
        });
}
