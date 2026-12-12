/* =================================================================
   CareConnect · Channel Form JS
   All JS in one static file - Razor never processes this.
   ================================================================= */

/* ── Tabs ─────────────────────────────────────────────── */
var TABS=['transport','retry','compliance','transform'],curTab=0;
document.querySelectorAll('.chtab-btn').forEach(function(b){b.addEventListener('click',function(){swTab(b.dataset.tab);});});
/* channel-form.js is also loaded by the Transformation page — guard channel-only code */
function swTab(name){
    var idx=TABS.indexOf(name);if(idx<0)return;
    TABS.forEach(function(t){var p=document.getElementById('tp-'+t);if(p)p.style.display=t===name?'block':'none';});
    document.querySelectorAll('.chtab-btn').forEach(function(b){b.classList.toggle('on',b.dataset.tab===name);});
    curTab=idx;
    var bp=document.getElementById('btn-prev'),bn=document.getElementById('btn-next'),bs=document.getElementById('btn-submit');
    if(bp)bp.style.display=idx>0?'':'none';
    if(bn)bn.style.display=idx<TABS.length-1?'':'none';
    if(bs)bs.style.display=idx===TABS.length-1?'':'none';
    if(name==='retry')drawRetry();
    if(name==='compliance')setTimeout(updateScore,50);
    if(name==='transform'&&document.getElementById('tx-script')){loadMsgTypeMappings();loadMsgTypeScript();}
}
/* BUG-025/026/027/028/009/010: Validate required fields before advancing the wizard */
function validateTab(idx){
    var errs=[];
    if(idx===0){
        // Transport tab
        var clientSel=document.querySelector('[name="ClientId"]');
        var nameFld=document.querySelector('[name="Name"]');
        var hostFld=document.querySelector('[name="SourceHost"]');
        var portFld=document.getElementById('srcPort');
        var proto=srcProtoName()||'MLLP';
        var destUrl=(document.querySelector('[name="DestinationUrl"]')||{}).value||'';
        var destProtoEl=document.querySelector('[name="DestProtocol"]');
        var destProto=destProtoEl&&destProtoEl.options&&destProtoEl.selectedIndex>=0?destProtoEl.options[destProtoEl.selectedIndex].text:((destProtoEl||{}).value||'');
        if(clientSel&&!clientSel.value)errs.push('Please select a Client / Organisation.');
        if(nameFld&&!nameFld.value.trim())errs.push('Channel Name is required.');
        // BUG-025: Listen host required for network protocols
        if(hostFld&&!hostFld.value.trim()&&proto!=='FilePolling'&&proto!=='FolderWatch'&&proto!=='Database'&&proto!=='Sftp'&&proto!=='HttpGet')
            errs.push('Listen Host is required (e.g. 0.0.0.0 to bind all interfaces).');
        if(portFld&&proto!=='FilePolling'&&proto!=='FolderWatch'&&proto!=='Database'&&proto!=='Sftp'&&proto!=='HttpGet'){
            
            var p=parseInt(portFld.value);
            if(isNaN(p)||p<1||p>65535)errs.push('Source Port must be between 1 and 65535.');
            // BUG-010: surface port-in-use errors visibly (cannot detect in browser; warn to check)
            if(p>0&&p<1024)errs.push('Warning: Port '+p+' is a privileged port and may require elevated permissions.');
        }
        if(proto==='HttpGet'&&!((document.querySelector('[name="HttpSourceUrl"]')||{}).value||'').trim())
            errs.push('Enter the URL CareConnect should read (HTTP GET source).');
        // BUG-028: HttpPost destination must have a URL
        if((destProto==='HttpPost'||destProto==='HttpGet')&&!destUrl.trim())
            errs.push('Destination URL is required for HTTP '+destProto.replace('Http','')+' protocol.');
        // Creation wizard: source and destination must pass their connection tests first
        if(/\/Channel\/Create/i.test(location.pathname)){
            if(!window.ccTest.src)errs.push('Click "Test source" and get a green result before continuing.');
            var du2=((document.querySelector('[name="DestinationUrl"]')||{}).value||'').trim();
            if(du2&&!window.ccTest.dst)errs.push('Click "Test destination" and get a green result before continuing (or clear the destination if this channel has none).');
        }
    }else if(idx===1){
        // Retry tab — BUG-026: MaxRetries <= 20, BUG-027: MaxDelay >= InitialDelay
        var maxR=parseInt((document.getElementById('max-retries')||{}).value);
        var initD=parseInt((document.getElementById('init-delay')||{}).value);
        var maxD=parseInt((document.getElementById('max-delay')||{}).value);
        if(isNaN(maxR)||maxR<1)errs.push('Max Retries must be at least 1.');
        if(!isNaN(maxR)&&maxR>20)errs.push('Max Retries cannot exceed 20.');
        if(isNaN(initD)||initD<1)errs.push('Initial Delay must be at least 1 second.');
        if(isNaN(maxD)||maxD<1)errs.push('Max Retry Delay must be at least 1 second.');
        if(!isNaN(maxD)&&!isNaN(initD)&&maxD<initD)errs.push('Max Retry Delay must be ≥ Initial Delay ('+initD+' s).');
    }
    return errs;
}
function nextTab(){
    var errs=validateTab(curTab);
    if(errs.length){
        var panelId='tp-'+TABS[curTab];
        var box=document.getElementById('wizard-err');
        if(!box){box=document.createElement('div');box.id='wizard-err';box.style.cssText='background:#fef2f2;border:1px solid #fca5a5;border-radius:6px;padding:8px 12px;font-size:.82rem;color:#dc2626;margin-bottom:8px;';
        var panel=document.getElementById(panelId);if(panel)panel.insertBefore(box,panel.firstChild);}
        box.innerHTML=errs.map(function(e){return '&#x26A0; '+e;}).join('<br>');
        // The Next button sits at the bottom of a long form: bring the message into view
        try{box.scrollIntoView({behavior:'smooth',block:'center'});}catch(e){}
        return;
    }
    var box=document.getElementById('wizard-err');if(box)box.remove();
    // New channel: save it as a Draft first, then the Transformation workbench opens on the saved channel.
    var isNew=!(parseInt((document.querySelector('[name="Id"]')||{}).value,10)>0);
    if(isNew&&TABS[curTab]==='compliance'){
        var f=document.getElementById('ContinueToTransform');
        if(f){f.value='true';var fm=f.form;if(fm.requestSubmit)fm.requestSubmit();else fm.submit();return;}
    }
    if(curTab<TABS.length-1)swTab(TABS[curTab+1]);
}
function ccFitFrame(fr){
    function fit(){try{var d=fr.contentDocument;if(d&&d.documentElement)fr.style.height=(d.documentElement.scrollHeight+40)+'px';}catch(e){}}
    fit();setInterval(fit,800);
}
document.addEventListener('DOMContentLoaded',function(){
    var t=(new URLSearchParams(location.search).get('tab')||'').toLowerCase();
    if(t&&TABS.indexOf(t)>=0)swTab(t);
});
/* BUG-009: Validate all tabs before final submit; BUG-014: serialize routing rules */
document.addEventListener('DOMContentLoaded',function(){
    var form=document.querySelector('form[action*="Channel"]');
    if(!form)return;
    form.addEventListener('submit',function(e){
        // BUG-014: always serialize routing rules to hidden field before submit
        serializeRoutingRules();
        for(var i=0;i<TABS.length-1;i++){
            var errs=validateTab(i);
            if(errs.length){
                e.preventDefault();
                swTab(TABS[i]);
                var panelId='tp-'+TABS[i];
                var box=document.getElementById('wizard-err');
                if(!box){box=document.createElement('div');box.id='wizard-err';box.style.cssText='background:#fef2f2;border:1px solid #fca5a5;border-radius:6px;padding:8px 12px;font-size:.82rem;color:#dc2626;margin-bottom:8px;';
                var panel=document.getElementById(panelId);if(panel)panel.insertBefore(box,panel.firstChild);}
                box.innerHTML='Please fix these issues in the '+TABS[i]+' tab:<br>'+errs.map(function(er){return '&#x26A0; '+er;}).join('<br>');
                try{box.scrollIntoView({behavior:'smooth',block:'center'});}catch(e2){}
                return;
            }
        }
    });
});
function prevTab(){if(curTab>0)swTab(TABS[curTab-1]);}

/* ── Status hints ─────────────────────────────────────── */
var STATUS_HINTS={Draft:'Config in progress',Active:'Channel live',Running:'Engine processing batch',Processing:'Mid-transform',Inactive:'Paused',Error:'Check audit log',Disabled:'Admin disabled',Retry:'Retrying after failure'};
(function(){var sel=document.getElementById('status-sel'),h=document.getElementById('status-hint');if(!sel||!h)return;function up(){h.textContent=STATUS_HINTS[sel.value]||'';}sel.addEventListener('change',up);up();})();

/* ── Source protocol ──────────────────────────────────── */
/* The select's option values are enum numbers (0,1,3...); the option text is the protocol name. */
function srcProtoName(){
    var el=document.getElementById('srcProto');
    if(!el)return '';
    var o=el.options&&el.options[el.selectedIndex];
    var t=o?(o.text||'').trim():'';
    return t||el.value||'';
}
function onSrcProto(fromUser){
    var v=srcProtoName();
    var pm={MLLP:'6661',HttpPost:'8080',HttpGet:'8080'};  // non-network protocols keep the existing port value (it is a required number)
    var pe=document.getElementById('srcPort');if(fromUser===true&&pe&&pm[v]!==undefined)pe.value=pm[v];  // only on a user change, never on page load
    var mo=document.getElementById('mllp-opts'),
        fo=document.getElementById('file-opts'),
        fw=document.getElementById('folder-opts');
    if(mo)mo.style.display=v==='MLLP'?'block':'none';
    if(fo)fo.style.display=v==='FilePolling'?'block':'none';
    // FolderWatch shows the dedicated folder-path config panel.
    if(fw)fw.style.display=v==='FolderWatch'?'block':'none';
    var sf=document.getElementById('sftp-opts');
    if(sf)sf.style.display=v==='Sftp'?'block':'none';
}
/* BUG-011/012: Actually validate URL before "pinging" */
function testConn(){
    // DEF-05: Protocol-aware ping \u2014 TCP for MLLP, HTTP HEAD otherwise, via server proxy.
    var el=document.getElementById('conn-result');if(!el)return;
    var urlEl=document.querySelector('[name="DestinationUrl"]');
    var protEl=document.querySelector('[name="DestProtocol"]');
    var url=(urlEl?urlEl.value:'').trim();
    var proto=(protEl?((protEl.options&&protEl.selectedIndex>=0?protEl.options[protEl.selectedIndex].text:'')||protEl.value):'HttpPost').trim();
    if(!url){el.style.color='var(--red)';el.textContent='\u26a0 Destination is empty \u2014 enter one first (or leave it empty if this channel has no destination).';return;}
    el.style.color='var(--muted)';el.textContent='Pinging\u2026';
    var tok=document.querySelector('input[name="__RequestVerificationToken"]');
    var headers={'Content-Type':'application/json'};
    if(tok)headers['RequestVerificationToken']=tok.value;
    var du=document.querySelector('[name="DestSftpUser"]'),dp=document.querySelector('[name="DestSftpPassword"]');
    fetch('/Channel/PingDestination',{method:'POST',headers:headers,body:JSON.stringify({url:url,protocol:proto,user:du?du.value:'',password:dp?dp.value:'',hostKey:((document.querySelector('[name="DestSftpHostKey"]')||{}).value||''),privateKey:((document.querySelector('[name="DestSftpPrivateKey"]')||{}).value||''),authHeader:((document.querySelector('[name="DestHttpAuthHeader"]')||{}).value||''),authToken:((document.querySelector('[name="DestHttpAuthToken"]')||{}).value||''),useTls:!!(document.querySelector('[name="MllpDestUseTls"]')||{}).checked,skipCert:!!(document.querySelector('[name="MllpDestSkipCertCheck"]')||{}).checked})})
        .then(function(r){return r.json();})
        .then(function(d){el.style.color=d.ok?'var(--green)':'var(--red)';el.textContent=d.message||'No response';window.ccTest.dst=!!d.ok;})
        .catch(function(err){el.style.color='var(--red)';el.textContent='\u2717 Network error: '+err.message;window.ccTest.dst=false;});
}

/* ── Routing ──────────────────────────────────────────── */
var DEST=['FHIR Server','Epic EHR','CareConnect API','Audit DB','All destinations'];
/* BUG-014: Serialize routing rules to hidden JSON field before submit */
function serializeRoutingRules(){
    var list=document.getElementById('routing-rules');if(!list)return;
    var rows=list.querySelectorAll('.ch-rrow');
    var rules=[];
    rows.forEach(function(row){
        var sels=row.querySelectorAll('select'),inp=row.querySelector('input[type="text"]');
        if(sels.length>=3&&inp)rules.push({field:(sels[0]||{}).value,op:(sels[1]||{}).value,value:inp.value,dest:(sels[2]||{}).value});
    });
    var hidden=document.getElementById('routing-rules-json');
    if(!hidden){hidden=document.createElement('input');hidden.type='hidden';hidden.name='RoutingRulesJson';hidden.id='routing-rules-json';var form=document.querySelector('form');if(form)form.appendChild(hidden);}
    hidden.value=JSON.stringify(rules);
}
/* BUG-013: Routing rule rows must be editable (not read-only inputs) */
function addRule(){
    var list=document.getElementById('routing-rules');if(!list)return;
    var opts=DEST.map(function(d){return '<option>'+d+'</option>';}).join('');
    var row=document.createElement('div');row.className='ch-rrow';
    /* BUG-013: inputs use full width so cells are editable; no readonly */
    row.innerHTML='<select style="min-width:130px"><option value="MSH.9.1" selected>MSH.9.1 (msg type)</option><option value="MSH.9.2">MSH.9.2 (event)</option><option value="PID.3">PID.3 (MRN)</option><option value="MSH.4">MSH.4 (facility)</option></select><select style="min-width:100px"><option value="equals" selected>equals</option><option value="contains">contains</option><option value="starts">starts with</option></select><input type="text" placeholder="value" style="min-width:90px;border:1px solid var(--border2);border-radius:4px;padding:4px 8px;font-size:.8rem;background:var(--white);color:var(--text)"/><span class="ch-rarr">&rarr;</span><select style="min-width:130px">'+opts+'</select><button type="button" class="ch-btn-del" onclick="this.closest(\'.ch-rrow\').remove()">&times;</button>';
    list.appendChild(row);
}
/* BUG-029: Empty filter script should accept all messages, not reject */
function testFilter(){var ta=document.querySelector('[name="FilterScript"]'),el=document.getElementById('filter-result');if(!ta||!el)return;
    if(!ta.value.trim()){el.innerHTML='<span style="color:var(--green);font-weight:600">\u2713 No filter \u2014 all messages accepted</span>';return;}
    try{var msg={MSH:{'MSH.9':{'MSH.9.1':{toString:function(){return'ADT';}},'MSH.9.2':{toString:function(){return'A08';}}}}};var r=(new Function('msg',ta.value))(msg);el.innerHTML=r?'<span style="color:var(--green);font-weight:600">\u2713 ADT^A08 accepted</span>':'<span style="color:var(--red);font-weight:600">\u2717 ADT^A08 rejected</span>';}catch(e){el.innerHTML='<span style="color:var(--red)">Error: '+e.message+'</span>';}}

/* ── Retry ────────────────────────────────────────────── */
function drawRetry(){
    var n=Math.max(1,Math.min(8,parseInt((document.getElementById('max-retries')||{}).value)||3));
    var init=parseInt((document.getElementById('init-delay')||{}).value)||5;
    var maxD=parseInt((document.getElementById('max-delay')||{}).value)||300;
    var strat=(document.getElementById('backoff')||{value:'Exponential'}).value;
    var tl=document.getElementById('retry-tl'),lbl=document.getElementById('retry-labels');if(!tl)return;
    function delay(i){if(strat==='Fixed')return Math.min(init,maxD);if(strat==='Linear')return Math.min(init*(i+1),maxD);return Math.min(init*Math.pow(2,i),maxD);}
    var html='<div class="rt-node rt-ok">1</div>',dlbls=[];
    for(var i=0;i<n-1;i++){var d=delay(i);dlbls.push(d+'s');html+='<div class="rt-line"><span class="rt-lbl">'+d+'s</span></div><div class="rt-node '+(i<n-2?'rt-fail':'rt-wait')+'">'+(i+2)+'</div>';}
    html+='<div class="rt-line"><span class="rt-lbl">DLQ</span></div><div class="rt-node rt-dead">DLQ</div>';
    tl.innerHTML=html;if(lbl)lbl.textContent='Delays: '+dlbls.join(' \u2192 ');
}
function simulateFailure(){
    var log=document.getElementById('sim-log');if(!log)return;
    var n=parseInt((document.getElementById('max-retries')||{}).value)||3;
    var init=parseInt((document.getElementById('init-delay')||{}).value)||5;
    var strat=(document.getElementById('backoff')||{value:'Exponential'}).value;
    log.style.display='block';log.innerHTML='';
    function delay(i){if(strat==='Fixed')return Math.min(init,300);if(strat==='Linear')return Math.min(init*(i+1),300);return Math.min(init*Math.pow(2,i),300);}
    function ts(){return new Date().toTimeString().split(' ')[0];}
    function ln(c,m){return '<div style="color:'+c+'">'+m+'</div>';}
    var lines=[ln('#93C5FD','['+ts()+'] ADT^A08 received'),ln('#FCA5A5','['+ts()+'] Destination unreachable — attempt 1/'+n)];
    for(var i=0;i<n-1;i++){var d=delay(i);lines.push(ln('#FCD34D','['+ts()+'] Retry '+(i+1)+'/'+n+' in '+d+'s ('+strat+')'));lines.push(ln('#FCA5A5','['+ts()+'] Failed — attempt '+(i+2)+'/'+n));}
    lines.push(ln('#FCA5A5','['+ts()+'] Max retries exceeded'));lines.push(ln('#475569','['+ts()+'] \u2192 Dead-letter queue'));
    var idx=0;function next(){if(idx>=lines.length)return;log.innerHTML+=lines[idx++];log.scrollTop=log.scrollHeight;setTimeout(next,480);}next();
}

/* ── Compliance ───────────────────────────────────────── */
/* Bug 30 fix: update indicator dot when checkbox toggled */
function updateDot(cb, dotId) {
    var dot = document.getElementById(dotId);
    if (!dot) return;
    var isPhi = dotId === 'dot-phi';
    if (cb.checked) {
        dot.className = 'ch-cdot ch-cok';
        dot.textContent = '✓';
    } else {
        dot.className = 'ch-cdot ' + (isPhi ? 'ch-cwarn' : 'ch-coff');
        dot.textContent = isPhi ? '!' : '○';
    }
}
function updateScore(){
    // Bug 6 fix: score reflects actual compliance controls including SSN penalty
    var chks=[{el:document.querySelector('[name="EncryptAtRest"]'),id:'sc-encrypt'},{el:document.querySelector('[name="AuditAllMessages"]'),id:'sc-audit'},{el:document.querySelector('[name="ValidateFhirProfile"]'),id:'sc-fhir'},{el:document.querySelector('[name="MaskPhiInLogs"]'),id:'sc-phi'}];
    var ssnEl=document.querySelector('[name="SendSsn"]');
    var cnt=chks.filter(function(c){return c.el&&c.el.checked;}).length;
    // Bug 6 fix: deduct 25 if SSN exposure is enabled (TLS cannot compensate PHI exposure)
    var ssnPenalty=(ssnEl&&ssnEl.checked)?25:0;
    var score=Math.max(0,cnt*25-ssnPenalty);
    var col=score===100?'var(--green)':score>=50?'var(--amber)':'var(--red)';
    var arc=document.getElementById('score-arc'),val=document.getElementById('score-val'),lbl=document.getElementById('score-label');
    if(arc){arc.setAttribute('stroke-dashoffset',201-201*score/100);arc.setAttribute('stroke',col);}
    if(val){val.textContent=score+'%';val.style.color=col;}
    if(lbl){lbl.textContent=score===100?'Good \u2713':score>=50?'Needs attention':'At risk';lbl.style.color=col;}
    var labels=['Encrypt at rest','Audit all messages','FHIR profile validation','PHI masking'];
    chks.forEach(function(c,i){var el=document.getElementById(c.id);if(!el)return;var on=c.el&&c.el.checked;el.textContent=(on?'\u2713 ':'\u25CB ')+labels[i];el.className='ch-sc-row'+(on?' done':'');});
    // Bug 6 fix: show SSN warning row in score panel
    var ssnRow=document.getElementById('sc-ssn');
    if(!ssnRow){ssnRow=document.createElement('div');ssnRow.id='sc-ssn';ssnRow.className='ch-sc-row';var scoreWrap=document.getElementById('sc-encrypt');if(scoreWrap)scoreWrap.closest('.ch-score-rows')&&scoreWrap.closest('.ch-score-rows').appendChild(ssnRow)||document.getElementById('sc-phi')&&document.getElementById('sc-phi').parentNode&&document.getElementById('sc-phi').parentNode.appendChild(ssnRow);}
    if(ssnRow){var ssnOn=ssnEl&&ssnEl.checked;ssnRow.textContent=(ssnOn?'\u26A0 ':'\u2713 ')+'SSN in output'+(ssnOn?' (\u221225%)':'');ssnRow.className='ch-sc-row'+(ssnOn?' warn':' done');}
}
document.querySelectorAll('[name="EncryptAtRest"],[name="AuditAllMessages"],[name="ValidateFhirProfile"],[name="MaskPhiInLogs"],[name="SendSsn"]').forEach(function(el){el.addEventListener('change',updateScore);});

/* Bug 26 fix: warn when EncryptAtRest is on but destination URL is plain http:// */
(function(){
    function checkTlsMismatch(){
        var enc=document.querySelector('[name="EncryptAtRest"]');
        var dest=document.querySelector('[name="DestinationUrl"]');
        var warn=document.getElementById('tls-url-warn');
        if(!enc||!dest)return;
        var needsWarn=enc.checked&&dest.value&&dest.value.trim().toLowerCase().startsWith('http://');
        if(needsWarn){
            if(!warn){
                warn=document.createElement('div');warn.id='tls-url-warn';
                warn.style.cssText='background:#fffbeb;border:1px solid #fbbf24;border-radius:4px;padding:6px 10px;font-size:.8rem;color:#92400e;margin-top:4px;';
                warn.textContent='⚠️ Encrypt at Rest is enabled but Destination URL uses http:// (unencrypted). Use https:// for HIPAA compliance.';
                dest.parentNode.appendChild(warn);
            }
        }else{if(warn)warn.remove();}
    }
    var encEl=document.querySelector('[name="EncryptAtRest"]');
    var destEl=document.querySelector('[name="DestinationUrl"]');
    if(encEl)encEl.addEventListener('change',checkTlsMismatch);
    if(destEl)destEl.addEventListener('input',checkTlsMismatch);
    checkTlsMismatch();
})();

/* =================================================================
   TRANSFORMATION TAB — 4 user requirements:
   1. Direction  2. Message Type  3. Live Preview  4. Upload/Output
   ================================================================= */
var curDir='xml2hl7', curType='ADT';

var SEG_COLOR={MSH:'#0369A1',EVN:'#7C3AED',PID:'#059669',PV1:'#D97706',IN1:'#DC2626',IN2:'#B91C1C',GT1:'#0891B2',FT1:'#16A34A',SCH:'#7C3AED',AIG:'#0369A1',AIL:'#D97706',AIP:'#059669',STF:'#DC2626',MFI:'#0891B2',PRA:'#16A34A',OBR:'#7C3AED',OBX:'#0369A1'};

/* Clean descriptions — no file references */
var MSG_DESCS={
    ADT:'<strong>ADT A04 / A08</strong> &mdash; Patient registration and update.<br><small style="color:var(--muted)">Segments: MSH &middot; EVN &middot; PID (name, DOB, gender, race, ethnicity, address, home/work phone, email, SSN, death indicator) &middot; PV1 (attending, referring, PCP) &middot; IN1/IN2 (insurance loop with insured SSN) &middot; GT1 (guarantor)</small>',
    SIU:'<strong>SIU S12 / S14 / S15</strong> &mdash; Appointment new, update, or cancel.<br><small style="color:var(--muted)">Segments: MSH &middot; SCH (appt time, duration, status, filler contact, entered-by) &middot; PID &middot; AIG (resource) &middot; PV1 (locations) &middot; AIL (facility) &middot; AIP (provider)</small>',
    MFN:'<strong>MFN M02</strong> &mdash; Provider / practitioner master file update.<br><small style="color:var(--muted)">Segments: MSH &middot; MFI &middot; STF (name, gender, DOB, status, department, service, phone, address) &middot; PRA</small>',
    DFT:'<strong>DFT P03</strong> &mdash; Financial / billing transaction.<br><small style="color:var(--muted)">Segments: MSH &middot; EVN &middot; PID (DOB 8-char, postal default 78701) &middot; PV1 (facility, providers) &middot; FT1 loop (date, type/code/qty/amount, ICD-9 + ICD-10 dual rows, discount DS extra row)</small>',
    ORU:'<strong>ORU R01</strong> &mdash; Observation / lab result.<br><small style="color:var(--muted)">Segments: MSH &middot; PID &middot; OBR (ordered test, datetime) &middot; OBX (result value, units, reference range, abnormal flag, status)</small>'
};

/* Field mappings per type — clean, no file refs */
var MSG_MAPS={
    ADT:[
        {seg:'MSH',src:'MessageHeader/SendingApplication',tgt:'MSH.3.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/SendingFacility',tgt:'MSH.4.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/ReceivingApplication',tgt:'MSH.5.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/ReceivingFacility',tgt:'MSH.6.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/MessageType/Message',tgt:'MSH.9.1',rule:'ADT'},
        {seg:'MSH',src:'MessageHeader/MessageType/SubMessage',tgt:'MSH.9.2',rule:'A04 or A08'},
        {seg:'MSH',src:'MessageHeader/MessageControlId',tgt:'MSH.10.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/ProcessingId',tgt:'MSH.11.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/VersionId',tgt:'MSH.12.1',rule:'if not empty'},
        {seg:'EVN',src:'MessageHeader/DateTimeofMessage',tgt:'EVN.2.1',rule:'DateUtil convert'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/MedicalRecordNumber',tgt:'PID.3.1',rule:'MRN — Bug22 fix'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonName/LastName',tgt:'PID.5.1',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonName/FirstName',tgt:'PID.5.2',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonName/MiddleName',tgt:'PID.5.3',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/suffix',tgt:'PID.5.4',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/Prefix',tgt:'PID.5.5',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/Degree',tgt:'PID.5.6',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/DateOfBirth',tgt:'PID.7.1',rule:'yyyyMMdd'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/Gender',tgt:'PID.8.1',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Race/Code',tgt:'PID.10[0].1',rule:'if Race exists'},
        {seg:'PID',src:'DemographicEntity/Patient/Race/Name',tgt:'PID.10[0].2',rule:'if Race exists'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonAddress/StreetAddress1',tgt:'PID.11.1',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonAddress/City',tgt:'PID.11.3',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonAddress/State',tgt:'PID.11.4',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonAddress/PostalCode',tgt:'PID.11.5',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonAddress/Country',tgt:'PID.11.6',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonAddress/County',tgt:'PID.11.9',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonPhoneNumber[1]/Number',tgt:'PID.13',rule:'home phone'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonPhoneNumber[2]/Number',tgt:'PID.14',rule:'work phone'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonEmailAddress/EmailAddress',tgt:'PID.13.4',rule:'email'},
        {seg:'PID',src:'DemographicEntity/Patient/PreferredCommunicationCode',tgt:'PID.15.1',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/MaritalStatus',tgt:'PID.16.1',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Account/AccountNumber',tgt:'PID.18.1',rule:'account'},
        {seg:'PID',src:'DemographicEntity/Patient/SSNumber',tgt:'PID.19.1',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/EthnicityCode',tgt:'PID.22.1',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/EthnicityDesc',tgt:'PID.22.2',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/PatientDeathIndicator',tgt:'PID.30.1',rule:'if not empty'},
        {seg:'PV1',src:'DemographicEntity/Patient/PatientClass',tgt:'PV1.2.1',rule:'if not empty'},
        {seg:'PV1',src:'DemographicEntity/Provider/ProviderAccount/ProviderCode',tgt:'PV1.7.1',rule:'attending'},
        {seg:'PV1',src:'DemographicEntity/Provider/Person/PersonName/LastName',tgt:'PV1.7.2',rule:'PersonTypeId=2'},
        {seg:'PV1',src:'DemographicEntity/Provider/Person/PersonName/FirstName',tgt:'PV1.7.3',rule:''},
        {seg:'PV1',src:'DemographicEntity/ReferringProvider/.../Code',tgt:'PV1.8.1',rule:'referring, PersonTypeId=4'},
        {seg:'PV1',src:'DemographicEntity/PCP/PCPAccount/PCPCode',tgt:'PV1.9.1',rule:'PCP, PersonTypeId=6'},
        {seg:'IN1',src:'IN/Insurance[n]/SetId',tgt:'IN1[n].1.1',rule:'loop n=1..N'},
        {seg:'IN1',src:'IN/Insurance[n]/InsuranceCompanyCode',tgt:'IN1[n].3.1',rule:'loop'},
        {seg:'IN1',src:'IN/Insurance[n]/InsuranceCompanyName',tgt:'IN1[n].4.1',rule:'loop'},
        {seg:'IN1',src:'IN/Insurance[n]/PlanType',tgt:'IN1[n].15.1',rule:'G / D / F'},
        {seg:'IN1',src:'IN/Insurance[n]/RelationshiptoPatient',tgt:'IN1[n].17.1',rule:'SELF / SPOUSE'},
        {seg:'IN1',src:'IN/Insurance[n]/DateofBirth',tgt:'IN1[n].18.1',rule:'yyyyMMdd'},
        {seg:'IN1',src:'IN/Insurance[n]/BillingStatus',tgt:'IN1[n].32.1',rule:'P / S / T'},
        {seg:'IN1',src:'IN/Insurance[n]/Sex',tgt:'IN1[n].43.1',rule:''},
        {seg:'IN2',src:'IN/Insurance[n]/InsuredsSSNumber',tgt:'IN2[n].2.1',rule:'SSN per insurer'},
        {seg:'GT1',src:'Gurantor/SetId',tgt:'GT1.1.1',rule:'if not empty'},
        {seg:'GT1',src:'Gurantor/GuarantorAccount/GuarantorCode',tgt:'GT1.2.1',rule:'if not empty'},
        {seg:'GT1',src:'Gurantor/Person/PersonName/LastName',tgt:'GT1.3.1',rule:'PersonTypeId=10'},
        {seg:'GT1',src:'Gurantor/Person/PersonName/FirstName',tgt:'GT1.3.2',rule:''},
        {seg:'GT1',src:'Gurantor/Person/PersonAddress/City',tgt:'GT1.5.3',rule:''},
        {seg:'GT1',src:'Gurantor/Person/PersonAddress/State',tgt:'GT1.5.4',rule:''},
        {seg:'GT1',src:'Gurantor/Person/PersonAddress/PostalCode',tgt:'GT1.5.5',rule:''},
        {seg:'GT1',src:'Gurantor/Person/DateOfBirth',tgt:'GT1.8.1',rule:'yyyyMMdd'},
        {seg:'GT1',src:'Gurantor/Person/Gender',tgt:'GT1.9.1',rule:'if not empty'},
        {seg:'GT1',src:'Gurantor/SSNumber',tgt:'GT1.12.1',rule:'if not empty'}
    ],
    SIU:[
        {seg:'MSH',src:'MessageHeader/SendingApplication',tgt:'MSH.3.1',rule:'SIU guard'},
        {seg:'MSH',src:'MessageHeader/SendingFacility',tgt:'MSH.4.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/MessageType/Message',tgt:'MSH.9.1',rule:'SIU'},
        {seg:'MSH',src:'MessageHeader/MessageType/SubMessage',tgt:'MSH.9.2',rule:'S12/S14/S15'},
        {seg:'MSH',src:'MessageHeader/MessageControlId',tgt:'MSH.10.1',rule:'if not empty'},
        {seg:'SCH',src:'Appointment/AppointmentAccount/AccountNumber',tgt:'SCH.1.1',rule:''},
        {seg:'SCH',src:'Appointment/EncounterNumber',tgt:'SCH.2.1',rule:'if not empty'},
        {seg:'SCH',src:'Appointment/AppointmentDescriptionCode',tgt:'SCH.6.1',rule:'if not empty'},
        {seg:'SCH',src:'Appointment/AppointmentDescription',tgt:'SCH.6.2',rule:'if not empty'},
        {seg:'SCH',src:'Appointment/Duration',tgt:'SCH.11.3',rule:'if not empty'},
        {seg:'SCH',src:'Appointment/AppointmentDateTime',tgt:'SCH.11.4',rule:'DateUtil ISO8601'},
        {seg:'SCH',src:'Appointment/OutTime',tgt:'SCH.11.5',rule:'DateUtil ISO8601'},
        {seg:'SCH',src:'Appointment/FillerContactPerson/Person/Id',tgt:'SCH.16.1',rule:'PersonTypeId=16'},
        {seg:'SCH',src:'Appointment/EnteredByPerson/Person/Id',tgt:'SCH.20.1',rule:'PersonTypeId=17'},
        {seg:'SCH',src:'Appointment/AppointmentStatus',tgt:'SCH.25.1',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/MedicalRecordNumber',tgt:'PID.3.1',rule:'MRN — Bug22 fix'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonName/LastName',tgt:'PID.5.1',rule:''},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonName/FirstName',tgt:'PID.5.2',rule:''},
        {seg:'PID',src:'DemographicEntity/Patient/Person/DateOfBirth',tgt:'PID.7.1',rule:'yyyyMMdd'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/Gender',tgt:'PID.8.1',rule:''},
        {seg:'AIG',src:'Appointment/AppointmentScheduling/SetId',tgt:'AIG.1.1',rule:'if AIG length>0'},
        {seg:'AIG',src:'Appointment/AppointmentScheduling/ProviderAccount/Id',tgt:'AIG.3.1',rule:''},
        {seg:'AIG',src:'Appointment/AppointmentScheduling/ResourceType/Identifier',tgt:'AIG.4.1',rule:''},
        {seg:'PV1',src:'DemographicEntity/Patient/PatientClass',tgt:'PV1.2.1',rule:''},
        {seg:'PV1',src:'Appointment/AssignedNurseUnit',tgt:'PV1.3.1',rule:''},
        {seg:'PV1',src:'Appointment/AssignedRoom',tgt:'PV1.3.2',rule:''},
        {seg:'PV1',src:'Appointment/AssignedFacility',tgt:'PV1.3.4',rule:''},
        {seg:'PV1',src:'DemographicEntity/Provider/ProviderAccount/ProviderCode',tgt:'PV1.7.1',rule:'PersonTypeId=2'},
        {seg:'AIL',src:'Appointment/FacilityCode',tgt:'AIL.3.1',rule:'else PV1.3.4'},
        {seg:'AIL',src:'Appointment/FacilityName',tgt:'AIL.3.2',rule:'else PV1.6.4'},
        {seg:'AIL',src:'Appointment/Duration',tgt:'AIL.9.1',rule:''},
        {seg:'AIP',src:'DemographicEntity/Provider/ProviderAccount/ProviderCode',tgt:'AIP.3.1',rule:'else PV1.7.1'},
        {seg:'AIP',src:'DemographicEntity/Provider/Person/PersonName/LastName',tgt:'AIP.3.2',rule:''},
        {seg:'AIP',src:'DemographicEntity/Provider/Person/PersonName/FirstName',tgt:'AIP.3.3',rule:''}
    ],
    MFN:[
        {seg:'MSH',src:'MessageHeader/SendingApplication',tgt:'MSH.3.1',rule:'MFN M02'},
        {seg:'MSH',src:'MessageHeader/SendingFacility',tgt:'MSH.4.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/MessageType/Message',tgt:'MSH.9.1',rule:'MFN'},
        {seg:'MSH',src:'MessageHeader/MessageType/SubMessage',tgt:'MSH.9.2',rule:'M02'},
        {seg:'MSH',src:'MessageHeader/MessageControlId',tgt:'MSH.10.1',rule:''},
        {seg:'MFI',src:'(constant PRA)',tgt:'MFI.1.1',rule:'master file'},
        {seg:'MFI',src:'(constant UPD)',tgt:'MFI.3.1',rule:'update action'},
        {seg:'MFI',src:'(constant AL)',tgt:'MFI.6.1',rule:''},
        {seg:'STF',src:'ReferringProvider/ReferringProviderAccount/ReferringProviderCode',tgt:'STF.2.1',rule:''},
        {seg:'STF',src:'ReferringProvider/Person/PersonName/LastName',tgt:'STF.3.1',rule:'if STF.3 length>0'},
        {seg:'STF',src:'ReferringProvider/Person/PersonName/FirstName',tgt:'STF.3.2',rule:''},
        {seg:'STF',src:'ReferringProvider/Person/PersonName/MiddleName',tgt:'STF.3.3',rule:''},
        {seg:'STF',src:'ReferringProvider/Person/PersonTypeId',tgt:'STF.4.1',rule:'4'},
        {seg:'STF',src:'ReferringProvider/Person/Gender',tgt:'STF.5.1',rule:'if not empty'},
        {seg:'STF',src:'ReferringProvider/Person/DateOfBirth',tgt:'STF.6.1',rule:'yyyyMMdd'},
        {seg:'STF',src:'ReferringProvider/Person/Status',tgt:'STF.7.1',rule:'if not empty'},
        {seg:'STF',src:'ReferringProvider/Person/Department',tgt:'STF.8.1',rule:'if not empty'},
        {seg:'STF',src:'ReferringProvider/Person/Service',tgt:'STF.9.1',rule:'if not empty'},
        {seg:'STF',src:'ReferringProvider/Person/PersonPhoneNumber/Number',tgt:'STF.10[0]',rule:'area-num split'},
        {seg:'STF',src:'ReferringProvider/Person/PersonAddress/StreetAddress1',tgt:'STF.11.1',rule:'if not empty'},
        {seg:'STF',src:'ReferringProvider/Person/PersonAddress/City',tgt:'STF.11.3',rule:''},
        {seg:'STF',src:'ReferringProvider/Person/PersonAddress/State',tgt:'STF.11.4',rule:''},
        {seg:'STF',src:'ReferringProvider/Person/PersonAddress/PostalCode',tgt:'STF.11.5',rule:''},
        {seg:'PRA',src:'ReferringProvider/ReferringProviderAccount/ReferringProviderCode',tgt:'PRA.1.1',rule:''}
    ],
    DFT:[
        {seg:'MSH',src:'MessageHeader/SendingApplication',tgt:'MSH.3.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/SendingFacility',tgt:'MSH.4.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/ReceivingApplication',tgt:'MSH.5.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/ReceivingFacility',tgt:'MSH.6.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/DateOfMessage',tgt:'MSH.7.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/MessageType/Message',tgt:'MSH.9.1',rule:'DFT'},
        {seg:'MSH',src:'MessageHeader/MessageType/SubMessage',tgt:'MSH.9.2',rule:'P03'},
        {seg:'MSH',src:'MessageHeader/MessageControlId',tgt:'MSH.10.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/Version',tgt:'MSH.12.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/AcceptAcknowledgmentType',tgt:'MSH.15.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/ApplicationAcknowledgmentType',tgt:'MSH.16.1',rule:'if not empty'},
        {seg:'EVN',src:'Event/EventTypeCode',tgt:'EVN.1.1',rule:'if Event length>0'},
        {seg:'EVN',src:'Event/RecoredDateTime',tgt:'EVN.2.1',rule:'if not empty'},
        {seg:'EVN',src:'Event/SCMUserID',tgt:'EVN.5.1',rule:'if not empty'},
        {seg:'EVN',src:'Event/LastName',tgt:'EVN.5.2',rule:'if not empty'},
        {seg:'EVN',src:'Event/FirstName',tgt:'EVN.5.3',rule:'if not empty'},
        {seg:'EVN',src:'Event/MiddleName',tgt:'EVN.5.4',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/MedicalRecordNumber',tgt:'PID.3.1',rule:'MRN — Bug22 fix'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonName/LastName',tgt:'PID.5[0].1',rule:''},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonName/FirstName',tgt:'PID.5[0].2',rule:''},
        {seg:'PID',src:'DemographicEntity/Patient/Person/Dob',tgt:'PID.7.1',rule:'substring(0,8)'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/Gender',tgt:'PID.8.1',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonAddress/City',tgt:'PID.11.3',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonAddress/State',tgt:'PID.11.4',rule:'if not empty'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonAddress/PostalCode',tgt:'PID.11.5',rule:'default 78701'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonPhoneNumber/Number',tgt:'PID.13',rule:'split area+num'},
        {seg:'PID',src:'DemographicEntity/Patient/SSNumber',tgt:'PID.19.1',rule:'if not empty'},
        {seg:'PV1',src:'Billing/PatientClass',tgt:'PV1.2.1',rule:'if not empty'},
        {seg:'PV1',src:'DemographicEntity/Provider/Facility/Code',tgt:'PV1.3.1',rule:'if not empty'},
        {seg:'PV1',src:'DemographicEntity/Provider/Facility/Name',tgt:'PV1.3.4',rule:'if not empty'},
        {seg:'PV1',src:'DemographicEntity/Provider/ProviderAccount/ProviderCode',tgt:'PV1.7.1',rule:'attending'},
        {seg:'PV1',src:'DemographicEntity/ReferralProvider/ProviderAccount/ProviderCode',tgt:'PV1.8.1',rule:'referral'},
        {seg:'PV1',src:'DemographicEntity/PcpProvider/ProviderAccount/ProviderCode',tgt:'PV1.9.1',rule:'PCP'},
        {seg:'FT1',src:'Billing[j]/PostingDate',tgt:'FT1[i].4.1',rule:'substring(0,8) per loop'},
        {seg:'FT1',src:'Billing[j]/TransactionType',tgt:'FT1[i].6.1',rule:'per loop'},
        {seg:'FT1',src:'Billing[j]/TransactionCode',tgt:'FT1[i].7.1',rule:'per loop'},
        {seg:'FT1',src:'Billing[j]/TransactionQuantity',tgt:'FT1[i].10.1',rule:'per loop'},
        {seg:'FT1',src:'Billing[j]/TransactionAmount',tgt:'FT1[i].11.1',rule:'per loop'},
        {seg:'FT1',src:'Billing[j]/UnitCharge',tgt:'FT1[i].12.1',rule:'FT1.12.2=1'},
        {seg:'FT1',src:'Billing[j]/InsuranceCode',tgt:'FT1[i].14.1',rule:'per loop'},
        {seg:'FT1',src:'Billing[j]/ICD9DiagnosisCodeIdentifier',tgt:'FT1[i].19[0].1',rule:'ICD9 row'},
        {seg:'FT1',src:'Billing[j]/ICD9DiagnosisCodeText',tgt:'FT1[i].19[0].2',rule:''},
        {seg:'FT1',src:'Billing[j]/ICD10DiagnosisCodeIdentifier',tgt:'FT1[i].19[1].1',rule:'ICD10 row'},
        {seg:'FT1',src:'Billing[j]/ICD10DiagnosisCodeText',tgt:'FT1[i].19[1].2',rule:''},
        {seg:'FT1',src:'Billing[j]/ProcedureCode',tgt:'FT1[i].25.1',rule:'if not empty'},
        {seg:'FT1',src:'Billing[j]/ModifierCode',tgt:'FT1[i].26.1',rule:'if not empty'},
        {seg:'FT1',src:'Billing[j]/Discount',tgt:'FT1[i+1].6.1=DS',rule:'extra DS row'}
    ],
    ORU:[
        {seg:'MSH',src:'MessageHeader/SendingApplication',tgt:'MSH.3.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/SendingFacility',tgt:'MSH.4.1',rule:'if not empty'},
        {seg:'MSH',src:'MessageHeader/MessageType/Message',tgt:'MSH.9.1',rule:'ORU'},
        {seg:'MSH',src:'MessageHeader/MessageType/SubMessage',tgt:'MSH.9.2',rule:'R01'},
        {seg:'MSH',src:'MessageHeader/MessageControlId',tgt:'MSH.10.1',rule:''},
        {seg:'PID',src:'DemographicEntity/Patient/Person/MedicalRecordNumber',tgt:'PID.3.1',rule:'MRN — Bug22 fix'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonName/LastName',tgt:'PID.5.1',rule:''},
        {seg:'PID',src:'DemographicEntity/Patient/Person/PersonName/FirstName',tgt:'PID.5.2',rule:''},
        {seg:'PID',src:'DemographicEntity/Patient/Person/DateOfBirth',tgt:'PID.7.1',rule:'yyyyMMdd'},
        {seg:'PID',src:'DemographicEntity/Patient/Person/Gender',tgt:'PID.8.1',rule:''},
        {seg:'OBR',src:'Observation/OrderedTest/TestCode',tgt:'OBR.4.1',rule:''},
        {seg:'OBR',src:'Observation/OrderedTest/TestName',tgt:'OBR.4.2',rule:''},
        {seg:'OBR',src:'Observation/ObservationDateTime',tgt:'OBR.7.1',rule:'DateUtil'},
        {seg:'OBX',src:'Observation/Result/ValueType',tgt:'OBX.2.1',rule:''},
        {seg:'OBX',src:'Observation/Result/TestCode',tgt:'OBX.3.1',rule:''},
        {seg:'OBX',src:'Observation/Result/ObservationValue',tgt:'OBX.5',rule:''},
        {seg:'OBX',src:'Observation/Result/Units',tgt:'OBX.6.1',rule:''},
        {seg:'OBX',src:'Observation/Result/ReferenceRange',tgt:'OBX.7',rule:''},
        {seg:'OBX',src:'Observation/Result/AbnormalFlag',tgt:'OBX.8.1',rule:''},
        {seg:'OBX',src:'Observation/Result/ObservationStatus',tgt:'OBX.11.1',rule:''}
    ]
};

/* Transformer scripts per type (clean) */
var MSG_SCRIPTS={
    ADT:'// ADT A04/A08 Transformer Script\n// Segments: MSH EVN PID PV1 IN1 IN2 GT1\n\ntmp.MSH["MSH.9"]["MSH.9.1"] = "ADT";\ntmp.MSH["MSH.9"]["MSH.9.2"] = msg.SubMessage || "A08";\ntmp.PID["PID.3"]["PID.3.1"] = msg.Patient.AccountNumber;\ntmp.PID["PID.5"]["PID.5.1"] = msg.Patient.LastName;\ntmp.PID["PID.5"]["PID.5.2"] = msg.Patient.FirstName;\ntmp.PID["PID.7"]["PID.7.1"] = msg.Patient.DateOfBirth; // yyyyMMdd\ntmp.PID["PID.8"]["PID.8.1"] = msg.Patient.Gender;\ntmp.PV1["PV1.7"]["PV1.7.1"] = msg.Provider.Code;\ntmp.PV1["PV1.7"]["PV1.7.2"] = msg.Provider.LastName;\n\n// IN1 loop\nmsg.Insurance.forEach(function(ins, i) {\n  tmp.IN1[i]["IN1.3"]["IN1.3.1"] = ins.CompanyCode;\n  tmp.IN1[i]["IN1.4"]["IN1.4.1"] = ins.CompanyName;\n  tmp.IN2[i]["IN2.2"]["IN2.2.1"] = ins.InsuredSSN;\n});\n\n// GT1\nif (msg.Guarantor) {\n  tmp.GT1["GT1.2"]["GT1.2.1"] = msg.Guarantor.Code;\n  tmp.GT1["GT1.3"]["GT1.3.1"] = msg.Guarantor.LastName;\n}',
    SIU:'// SIU S12/S14/S15 Transformer Script\n// Segments: MSH SCH PID AIG PV1 AIL AIP\n\ntmp.MSH["MSH.9"]["MSH.9.1"] = "SIU";\ntmp.MSH["MSH.9"]["MSH.9.2"] = msg.SubMessage; // S12, S14, or S15\ntmp.SCH["SCH.1"]["SCH.1.1"] = msg.Appointment.AccountNumber;\ntmp.SCH["SCH.11"]["SCH.11.4"] = msg.Appointment.DateTime; // yyyyMMddHHmmss\ntmp.SCH["SCH.25"]["SCH.25.1"] = msg.Appointment.Status;\ntmp.PID["PID.3"]["PID.3.1"] = msg.Patient.AccountNumber;\ntmp.AIG["AIG.3"]["AIG.3.1"] = msg.Scheduling.ProviderId;\ntmp.AIL["AIL.3"]["AIL.3.1"] = msg.Appointment.FacilityCode;\ntmp.AIP["AIP.3"]["AIP.3.1"] = msg.Provider.Code;',
    MFN:'// MFN M02 Transformer Script\n// Segments: MSH MFI STF PRA\n\ntmp.MSH["MSH.9"]["MSH.9.1"] = "MFN";\ntmp.MSH["MSH.9"]["MSH.9.2"] = "M02";\ntmp.MFI["MFI.1"]["MFI.1.1"] = "PRA";\ntmp.MFI["MFI.3"]["MFI.3.1"] = "UPD";\ntmp.STF["STF.2"]["STF.2.1"] = msg.Provider.Code;\ntmp.STF["STF.3"]["STF.3.1"] = msg.Provider.LastName;\ntmp.STF["STF.3"]["STF.3.2"] = msg.Provider.FirstName;\ntmp.STF["STF.6"]["STF.6.1"] = msg.Provider.DateOfBirth; // yyyyMMdd\ntmp.STF["STF.7"]["STF.7.1"] = msg.Provider.Status;\ntmp.STF["STF.8"]["STF.8.1"] = msg.Provider.Department;\ntmp.PRA["PRA.1"]["PRA.1.1"] = msg.Provider.Code;',
    DFT:'// DFT P03 Transformer Script\n// Segments: MSH EVN PID PV1 FT1 (loop)\n\ntmp.MSH["MSH.9"]["MSH.9.1"] = "DFT";\ntmp.MSH["MSH.9"]["MSH.9.2"] = "P03";\ntmp.PID["PID.1"]["PID.1.1"] = "1"; // fixed\ntmp.PID["PID.3"]["PID.3.1"] = msg.Patient.AccountNumber;\ntmp.PID["PID.7"]["PID.7.1"] = msg.Patient.Dob.substring(0, 8); // 8 chars\ntmp.PID["PID.11"]["PID.11.5"] = msg.Patient.PostalCode || "78701";\ntmp.PV1["PV1.3"]["PV1.3.1"] = msg.Facility.Code;\n\n// FT1 billing loop\nmsg.Billing.forEach(function(b, i) {\n  tmp.FT1[i]["FT1.4"]["FT1.4.1"] = b.PostingDate.substring(0, 8);\n  tmp.FT1[i]["FT1.6"]["FT1.6.1"] = b.TransactionType;\n  tmp.FT1[i]["FT1.11"]["FT1.11.1"] = b.TransactionAmount;\n  tmp.FT1[i]["FT1.19"][0]["FT1.19.1"] = b.ICD9; // ICD-9 row\n  tmp.FT1[i]["FT1.19"][1]["FT1.19.1"] = b.ICD10; // ICD-10 row\n  if (b.Discount) {\n    tmp.FT1[i+1]["FT1.6"]["FT1.6.1"] = "DS"; // extra Discount row\n    tmp.FT1[i+1]["FT1.11"]["FT1.11.1"] = b.Discount;\n  }\n});',
    ORU:'// ORU R01 Transformer Script\n// Segments: MSH PID OBR OBX\n\ntmp.MSH["MSH.9"]["MSH.9.1"] = "ORU";\ntmp.MSH["MSH.9"]["MSH.9.2"] = "R01";\ntmp.PID["PID.3"]["PID.3.1"] = msg.Patient.AccountNumber;\ntmp.OBR["OBR.4"]["OBR.4.1"] = msg.Test.Code;\ntmp.OBR["OBR.4"]["OBR.4.2"] = msg.Test.Name;\ntmp.OBX["OBX.5"] = msg.Result.Value;\ntmp.OBX["OBX.6"]["OBX.6.1"] = msg.Result.Units;\ntmp.OBX["OBX.7"] = msg.Result.ReferenceRange;'
};

/* Segment snippet insertion */
var SEG_SEGMENTS={
    MSH:'// MSH\ntmp.MSH["MSH.3"]["MSH.3.1"] = msg.SendingApplication;\ntmp.MSH["MSH.4"]["MSH.4.1"] = msg.SendingFacility;\ntmp.MSH["MSH.9"]["MSH.9.1"] = msg.MessageType;',
    EVN:'// EVN\ntmp.EVN["EVN.1"]["EVN.1.1"] = msg.EventTypeCode;\ntmp.EVN["EVN.2"]["EVN.2.1"] = msg.EventDateTime;',
    PID:'// PID\ntmp.PID["PID.3"]["PID.3.1"] = msg.Patient.AccountNumber;\ntmp.PID["PID.5"]["PID.5.1"] = msg.Patient.LastName;\ntmp.PID["PID.7"]["PID.7.1"] = msg.Patient.DateOfBirth;',
    PV1:'// PV1\ntmp.PV1["PV1.2"]["PV1.2.1"] = msg.PatientClass;\ntmp.PV1["PV1.7"]["PV1.7.1"] = msg.Provider.Code;',
    IN1:'// IN1 loop\nmsg.Insurance.forEach(function(ins, i) {\n  tmp.IN1[i]["IN1.3"]["IN1.3.1"] = ins.CompanyCode;\n  tmp.IN2[i]["IN2.2"]["IN2.2.1"] = ins.InsuredSSN;\n});',
    FT1:'// FT1 loop\nmsg.Billing.forEach(function(b, i) {\n  tmp.FT1[i]["FT1.4"]["FT1.4.1"] = b.PostingDate.substring(0,8);\n  tmp.FT1[i]["FT1.6"]["FT1.6.1"] = b.TransactionType;\n});',
    SCH:'// SCH\ntmp.SCH["SCH.1"]["SCH.1.1"] = msg.Appointment.AccountNumber;\ntmp.SCH["SCH.11"]["SCH.11.4"] = msg.Appointment.DateTime;',
    STF:'// STF\ntmp.STF["STF.2"]["STF.2.1"] = msg.Provider.Code;\ntmp.STF["STF.3"]["STF.3.1"] = msg.Provider.LastName;\ntmp.STF["STF.6"]["STF.6.1"] = msg.Provider.DateOfBirth;'
};

/* Sample inputs */
var MSG_SAMPLES={
    ADT:'<Mainroot><MessageHeader><SendingApplication>Ntierprise</SendingApplication><SendingFacility>PSTest1</SendingFacility><MessageType><Message>ADT</Message><SubMessage>A08</SubMessage></MessageType><MessageControlId>1830-2015042010210456355</MessageControlId><ProcessingId>P</ProcessingId><VersionId>2.3</VersionId><DateTimeofMessage>2015-04-25T17:06:55</DateTimeofMessage></MessageHeader><DemographicEntity><Patient><Person><PersonName><LastName>Studd</LastName><FirstName>Salomi</FirstName></PersonName><DateOfBirth>1989-04-20</DateOfBirth><Gender>F</Gender><PersonAddress><StreetAddress1>Test address</StreetAddress1><City>NEW YORK</City><State>NY</State><PostalCode>20022</PostalCode></PersonAddress></Person><Account><AccountNumber>1830</AccountNumber></Account><SSNumber>123-45-7896</SSNumber></Patient><Provider><ProviderAccount><ProviderCode>ANNANE</ProviderCode></ProviderAccount><Person><PersonName><LastName>ANESTHESIA</LastName><FirstName>ANNE</FirstName></PersonName></Person></Provider></DemographicEntity><IN><Insurance><SetId>1</SetId><InsuranceCompanyCode>196</InsuranceCompanyCode><InsuranceCompanyName>BCBS OF MI</InsuranceCompanyName><PlanType>G</PlanType><RelationshiptoPatient>SELF</RelationshiptoPatient><BillingStatus>P</BillingStatus><InsuredsSSNumber>123-45-7896</InsuredsSSNumber></Insurance></IN><Gurantor><SetId>1830</SetId><GuarantorAccount><GuarantorCode>1830</GuarantorCode></GuarantorAccount><Person><PersonName><LastName>Studd</LastName><FirstName>Salomi</FirstName></PersonName><DateOfBirth>1989-04-20</DateOfBirth><Gender>F</Gender></Person><SSNumber>123-45-7896</SSNumber></Gurantor></Mainroot>',
    DFT:'<Mainroot><MessageHeader><SendingApplication>Ntierprise</SendingApplication><SendingFacility>PSTest1</SendingFacility><MessageType><Message>DFT</Message><SubMessage>P03</SubMessage></MessageType><MessageControlId>DFT-001</MessageControlId><ProcessingId>P</ProcessingId><Version>2.3</Version></MessageHeader><DemographicEntity><Patient><Account><AccountNumber>1830</AccountNumber></Account><Person><PersonName><LastName>Studd</LastName><FirstName>Salomi</FirstName></PersonName><Dob>19890420</Dob><Gender>F</Gender><PersonAddress><City>NEW YORK</City><State>NY</State><PostalCode>20022</PostalCode></PersonAddress></Person></Patient><Provider><Facility><Code>FAC01</Code><Name>PSTest1</Name></Facility><ProviderAccount><ProviderCode>ANNANE</ProviderCode></ProviderAccount><Person><PersonName><LastName>ANESTHESIA</LastName><FirstName>ANNE</FirstName></PersonName></Person></Provider></DemographicEntity><Billing><PostingDate>20240101</PostingDate><TransactionType>CG</TransactionType><TransactionCode>99213</TransactionCode><TransactionQuantity>1</TransactionQuantity><TransactionAmount>150.00</TransactionAmount><UnitCharge>150.00</UnitCharge><InsuranceCode>196</InsuranceCode><ICD9DiagnosisCodeIdentifier>272.4</ICD9DiagnosisCodeIdentifier><ICD9DiagnosisCodeText>Hyperlipidemia</ICD9DiagnosisCodeText><ICD10DiagnosisCodeIdentifier>E78.5</ICD10DiagnosisCodeIdentifier><ICD10DiagnosisCodeText>Hyperlipidemia unspecified</ICD10DiagnosisCodeText></Billing></Mainroot>',
    SIU:'<Mainroot><MessageHeader><SendingApplication>Ntierprise</SendingApplication><SendingFacility>PSTest1</SendingFacility><MessageType><Message>SIU</Message><SubMessage>S12</SubMessage></MessageType><MessageControlId>SIU-001</MessageControlId><ProcessingId>P</ProcessingId><VersionId>2.3</VersionId></MessageHeader><Appointment><AppointmentAccount><AccountNumber>9001</AccountNumber></AppointmentAccount><AppointmentDescriptionCode>ROUTINE</AppointmentDescriptionCode><AppointmentDescription>Routine Checkup</AppointmentDescription><AppointmentDateTime>2024-01-15T09:00:00</AppointmentDateTime><OutTime>2024-01-15T09:30:00</OutTime><Duration>30</Duration><AppointmentStatus>Booked</AppointmentStatus><FacilityCode>FAC01</FacilityCode><FacilityName>PSTest1 Clinic</FacilityName></Appointment><DemographicEntity><Patient><Account><AccountNumber>1830</AccountNumber></Account><Person><PersonName><LastName>Studd</LastName><FirstName>Salomi</FirstName></PersonName><DateOfBirth>1989-04-20</DateOfBirth><Gender>F</Gender></Person><PatientClass>O</PatientClass></Patient><Provider><ProviderAccount><ProviderCode>ANNANE</ProviderCode></ProviderAccount><Person><PersonName><LastName>ANESTHESIA</LastName><FirstName>ANNE</FirstName></PersonName></Person></Provider></DemographicEntity></Mainroot>',
    MFN:'<Mainroot><MessageHeader><SendingApplication>Ntierprise</SendingApplication><SendingFacility>PSTest1</SendingFacility><MessageType><Message>MFN</Message><SubMessage>M02</SubMessage></MessageType><MessageControlId>MFN-001</MessageControlId><ProcessingId>P</ProcessingId><VersionId>2.3</VersionId></MessageHeader><ReferringProvider><ReferringProviderAccount><ReferringProviderCode>SMITH001</ReferringProviderCode></ReferringProviderAccount><Person><PersonName><LastName>Smith</LastName><FirstName>John</FirstName></PersonName><Gender>M</Gender><DateOfBirth>1975-03-15</DateOfBirth><Status>A</Status><Department>CARDIOLOGY</Department><Service>CARDS</Service><PersonPhoneNumber><Number>212-5551234</Number></PersonPhoneNumber><PersonAddress><StreetAddress1>100 Medical Dr</StreetAddress1><City>New York</City><State>NY</State><PostalCode>10001</PostalCode></PersonAddress></Person></ReferringProvider></Mainroot>',
    ORU:'<Mainroot><MessageHeader><SendingApplication>Ntierprise</SendingApplication><SendingFacility>PSTest1</SendingFacility><MessageType><Message>ORU</Message><SubMessage>R01</SubMessage></MessageType><MessageControlId>ORU-001</MessageControlId><ProcessingId>P</ProcessingId><VersionId>2.3</VersionId></MessageHeader><DemographicEntity><Patient><Account><AccountNumber>1830</AccountNumber></Account><Person><PersonName><LastName>Studd</LastName><FirstName>Salomi</FirstName></PersonName><DateOfBirth>19890420</DateOfBirth><Gender>F</Gender></Person></Patient></DemographicEntity><Observation><OrderedTest><TestCode>CBC</TestCode><TestName>Complete Blood Count</TestName></OrderedTest><ObservationDateTime>2024-01-15T10:30:00</ObservationDateTime><Result><ValueType>NM</ValueType><TestCode>WBC</TestCode><ObservationValue>7.5</ObservationValue><Units>10*3/uL</Units><ReferenceRange>4.5-11.0</ReferenceRange><AbnormalFlag>N</AbnormalFlag><ObservationStatus>F</ObservationStatus></Result></Observation></Mainroot>'
};

/* 1. Direction */
function setDir(btn){
    document.querySelectorAll('#dir-btns .tf-dir-btn').forEach(function(b){b.classList.remove('on');});
    btn.classList.add('on');
    curDir=btn.dataset.dir;
    updateInputLabel();
    // DEF-07/DEF-39: sync output format pill + hidden select.
    // For hl72* directions swFmt MUST NOT be called (it would flip the pill to HL7v2 and
    // then curDir reads as xml2hl7 on next runPreview).  Instead update the hidden select
    // directly so the saved OutputFormat is correct when the form is submitted.
    var _dirFmtMap={
        'xml2fhir':'FHIRR4','xml2json':'JSON','xml2sql':'SQL',
        'hl72fhir':'FHIRR4','hl72json':'JSON','hl72sql':'SQL','hl72xml':'XML'
    };
    // BUG-FIX-ENUM-VAL: OutputFormat hidden select uses integer values (FHIRR4=0,HL7v2=1,JSON=2,SQL=3,XML=4).
    var _fmtToInt={FHIRR4:0,HL7v2:1,JSON:2,SQL:3,XML:4};
    if(curDir==='hl72fhir'||curDir==='hl72json'||curDir==='hl72sql'||curDir==='hl72xml'){
        // Update hidden select for model-binding but leave the visible pill alone
        var _sel=document.getElementById('out-fmt');
        var _hFmt=_dirFmtMap[curDir]||'HL7v2';
        if(_sel){var _iv=_fmtToInt[_hFmt];_sel.value=(_iv!==undefined?String(_iv):_hFmt);}
        // Highlight the matching pill without calling swFmt (which resets curDir indirectly via output label)
        document.querySelectorAll('.tf-fmt-pill').forEach(function(p){p.classList.remove('on');});
        var _hPill=document.querySelector('.tf-fmt-pill[data-fmt="'+_hFmt+'"]');
        if(_hPill)_hPill.classList.add('on');
        var _ol=document.getElementById('out-label');
        var _names={HL7v2:'HL7 v2.x',FHIRR4:'FHIR R4 JSON',JSON:'Generic JSON',SQL:'SQL Script',XML:'XML'};
        if(_ol)_ol.textContent='Output — '+(_names[_hFmt]||_hFmt);
    } else {
        var _activeFmt=_dirFmtMap[curDir]||'HL7v2';
        var _activePill=document.querySelector('.tf-fmt-pill[data-fmt="'+_activeFmt+'"]');
        if(_activePill)swFmt(_activePill);
    }
    // Update mapping column headers
    var thSrc=document.getElementById('ch-map-src-hdr')||document.getElementById('th-src');
    var thTgt=document.getElementById('ch-map-tgt-hdr')||document.getElementById('th-tgt');
    if(thSrc)thSrc.textContent=curDir==='hl72xml'?'HL7 Segment.Field':'XML Source Path';
    if(thTgt)thTgt.textContent=curDir==='hl72xml'?'XML Node Path':'HL7 / FHIR Target';
    // RE-RENDER mappings with direction (swapped columns for hl72xml)
    loadMsgTypeMappings();
}

/* BUG-033: Segment filter chips — which segments each type has */
var TYPE_SEGS={
    ADT:['MSH','EVN','PID','PV1','IN1','IN2','GT1'],
    SIU:['MSH','SCH','PID','AIG','PV1','AIL','AIP'],
    MFN:['MSH','MFI','STF','PRA'],
    DFT:['MSH','EVN','PID','PV1','FT1'],
    ORU:['MSH','PID','OBR','OBX']
};
var activeSegFilter=null;
function renderSegChips(){
    var area=document.getElementById('seg-chip-area');if(!area)return;
    var segs=TYPE_SEGS[curType]||[];
    area.innerHTML=segs.map(function(s){
        var col=SEG_COLOR[s]||'#6B7280';
        return '<span class="seg-chip" data-seg="'+s+'" onclick="filterSeg(\''+s+'\')" style="background:'+col+';color:#fff;cursor:pointer;padding:2px 8px;border-radius:4px;font-size:.72rem;font-weight:600;display:inline-block;margin:2px;opacity:1">'+s+'</span>';
    }).join('')+'<span class="seg-chip seg-chip-all" onclick="filterSeg(null)" style="background:var(--muted);color:#fff;cursor:pointer;padding:2px 8px;border-radius:4px;font-size:.72rem;font-weight:600;display:inline-block;margin:2px">ALL</span>';
    activeSegFilter=null;
}
function filterSeg(seg){
    activeSegFilter=seg;
    // Highlight active chip
    document.querySelectorAll('.seg-chip').forEach(function(c){
        c.style.opacity=(seg===null||c.dataset.seg===seg)?'1':'0.4';
        c.style.outline=(c.dataset.seg===seg)?'2px solid #fff':'none';
    });
    // Filter mapping rows in #mapping-list (channel form)
    var list=document.getElementById('mapping-list');
    if(list){
        list.querySelectorAll('.ch-mrow').forEach(function(row){
            if(!seg){row.style.display='';return;}
            // Each ch-mrow has source path as first input — check if it contains the segment prefix
            var src=(row.querySelector('input')||{}).value||'';
            row.style.display=(src.includes(seg+'.')||src.startsWith(seg+'/')||row.innerHTML.includes('>'+seg+'<'))?'':'none';
        });
    }
    // Filter mapping rows in #map-rows (transformation page)
    var tbody=document.getElementById('map-rows');
    if(tbody){
        tbody.querySelectorAll('tr').forEach(function(row){
            if(!seg){row.style.display='';return;}
            var segBadge=row.querySelector('.tf-seg');
            row.style.display=(segBadge&&segBadge.textContent===seg)?'':'none';
        });
    }
}

/* 2. Message Type */
function selectMsgType(btn){
    document.querySelectorAll('#type-btns .tf-type-btn').forEach(function(b){b.classList.remove('on');});
    btn.classList.add('on');curType=btn.dataset.type;
    var badge=document.getElementById('ch-type-badge');if(badge)badge.textContent=curType;
    var desc=document.getElementById('msgtype-desc');if(desc)desc.innerHTML=MSG_DESCS[curType]||'';
    renderSegChips();
    loadMsgTypeMappings();loadMsgTypeScript();
}
function loadMsgTypeMappings(){
    var maps=MSG_MAPS[curType];if(!maps)return;
    var rev=(curDir==='hl72xml');

    // ── Channel form: renders into #mapping-list as divs ─────────────
    var list=document.getElementById('mapping-list');
    if(list){
        list.innerHTML='';
        maps.forEach(function(m){
            var src=rev?m.tgt:m.src;
            var tgt=rev?m.src:m.tgt;
            var row=document.createElement('div');row.className='ch-mrow';
            row.innerHTML='<input type="text" class="mono-in" value="'+esc(src)+'" placeholder="source path"/>'
                +'<span style="color:var(--orange);font-weight:700;text-align:center">&rarr;</span>'
                +'<input type="text" value="'+esc(tgt)+'" placeholder="target" class="mono-in"/>'
                +'<input type="text" value="'+esc(m.rule)+'" placeholder="rule" style="font-size:.73rem"/>'
                +'<button type="button" class="ch-btn-del" onclick="this.closest(\'.ch-mrow\').remove();updCnt()">&times;</button>';
            list.appendChild(row);
        });
        updCnt();
    }

    // ── Transformation page: renders into #map-rows as 5-column table ───
    var tbody=document.getElementById('map-rows');
    if(tbody){
        var SEG_COL={MSH:'#0369A1',EVN:'#7C3AED',PID:'#059669',PV1:'#D97706',
            IN1:'#DC2626',IN2:'#B91C1C',GT1:'#0891B2',FT1:'#16A34A',
            SCH:'#7C3AED',AIG:'#0369A1',AIL:'#D97706',AIP:'#059669',
            STF:'#DC2626',MFI:'#0891B2',PRA:'#16A34A',OBR:'#7C3AED',OBX:'#0369A1'};
        var html='';
        maps.forEach(function(r){
            var propm=rev?r.tgt:r.src;   // ProPM path — always locked
            var tgt  =rev?r.src:r.tgt;   // HL7/FHIR target — always locked
            var col  =SEG_COL[r.seg]||'#6B7280';
            // Client path: look up auto-parsed value if available, else empty placeholder
            var clientPath = (window._clientPathMap && window._clientPathMap[propm]) || '';
            html+='<tr data-propm="'+esc(propm)+'">'
                // Col 1: client's own XML path — editable input
                +'<td class="tf-client-col"><input type="text" class="tf-client-input" '
                    +'value="'+esc(clientPath)+'" '
                    +'placeholder="e.g. Patient/MRN" '
                    +'title="Enter your XML node path that maps to this ProPM field" '
                    +'onchange="updateClientPath(this)"/>'
                +'</td>'
                // Col 2: ProPM path — locked, blue mono
                +'<td class="tf-src tf-propm-locked" title="ProPM Standard — certified by CareConnect">'+esc(propm)+'</td>'
                // Col 3: segment badge
                +'<td style="text-align:center;padding:4px 6px"><span class="tf-seg" style="background:'+col+'">'+r.seg+'</span></td>'
                // Col 4: HL7/FHIR target — locked, green mono
                +'<td class="tf-tgt">'+esc(tgt)+'</td>'
                // Col 5: rule
                +'<td class="tf-rule">'+esc(r.rule)+'</td>'
                +'</tr>';
        });
        tbody.innerHTML=html||'<tr><td colspan="5" style="text-align:center;color:var(--muted);padding:12px">No mappings</td></tr>';
        // Column headers
        var thC=document.getElementById('th-client'),thS=document.getElementById('th-src'),thT=document.getElementById('th-tgt');
        if(thC)thC.textContent='Your XML Node Path';
        if(thS)thS.textContent='ProPM XML Node Path';
        if(thT)thT.textContent=rev?'XML Node Path':'HL7 / FHIR Target';
        // Count badge
        var cnt=document.getElementById('mapping-count');
        if(cnt)cnt.textContent=maps.length+' rows ✓';
        // Auto-fill client paths from whatever is currently in the input textarea
        var ta=document.getElementById('tf-input');
        var txt=ta?ta.value.trim():'';
        if(txt && typeof autoFillClientPaths==='function') autoFillClientPaths(txt);
    }
}

// Store client path edits keyed by ProPM path
window._clientPathMap = window._clientPathMap || {};
function updateClientPath(input){
    var row=input.closest('tr');
    if(row&&row.dataset.propm) window._clientPathMap[row.dataset.propm]=input.value.trim();
}

// Auto-parse client XML and populate the client path column
// Auto-fill "Your XML Node Path" column from uploaded/pasted XML or HL7 v2.
// For XML: extracts real node paths from the DOM.
// For HL7 v2: maps known segment fields (PID.3.1 → MedicalRecordNumber etc).
function autoFillClientPaths(text){
    if(!text||!text.trim()) return;
    var rows=document.querySelectorAll('#map-rows tr[data-propm]');
    if(!rows||!rows.length) return;

    if(text.trimStart().startsWith('<')){
        // ── XML input: build tagName→fullPath map from client XML ──────────
        var xmlDoc;
        try{
            xmlDoc=new DOMParser().parseFromString(text,'application/xml');
            if(xmlDoc.querySelector('parsererror')) return;
        }catch(e){return;}

        // tagMap: lowercase tagName → path WITHOUT the root element
        // GetValue(doc, path) starts at doc.Root, so paths must NOT include the root tag
        // FIRST occurrence wins (shallowest / most-specific patient path beats repeats in Guarantor etc.)
        var tagMap={};
        var xmlRoot=xmlDoc.documentElement;
        (function walk(node,path){
            if(node.nodeType!==1) return;
            // Skip the root element itself — start paths from its children
            var p=path?path+'/'+node.tagName:(node===xmlRoot?'':node.tagName);
            if(p && !tagMap[node.tagName.toLowerCase()]) tagMap[node.tagName.toLowerCase()]=p;
            Array.from(node.children).forEach(function(c){walk(c,p);});
        })(xmlRoot,'');

        // ── Alias table: ProPM leaf (lowercase) → common vendor tag names ──
        // Covers Epic, Cerner, Allscripts, athenahealth, generic flat XML
        var xmlAliases={
            'firstname':         ['givenname','given_name','fname','first','f_name','patientfirstname','firstnm','given'],
            'lastname':          ['familyname','family_name','lname','last','surname','l_name','patientlastname','lastnm','family'],
            'middlename':        ['middlename','middle','middleinitial','mi','middlenm'],
            'dateofbirth':       ['dob','birthdate','birth_date','bdate','patientdob','birthdt','dateofbirth','birthDay'],
            'gender':            ['sex','administrativesex','gender','patientgender','gendercode','sexcode'],
            'medicalrecordnumber':['mrn','patientid','patient_id','patientidentifier','pid','memberid','record_id','recordnumber','patientmrn','mrnnumber'],
            'streetaddress1':    ['street','address','addressline1','addr1','streetaddress','address1','street1','streetline1','streetaddress1'],
            'streetaddress2':    ['address2','addressline2','addr2','street2','aptno','suite'],
            'city':              ['city','municipality','town','cityname'],
            'state':             ['state','region','province','statecode','st'],
            'postalcode':        ['zip','zipcode','postalcode','postal_code','postcode','zip5','postcode'],
            'country':           ['country','countrycode','nation'],
            'number':            ['phone','phonenumber','homephone','phone1','tel','primaryphone','contactphone'],
            'homephone':         ['homephone','phone','phonenumber','phone1','primaryphone','contactphone','tel'],
            'workphone':         ['workphone','businessphone','officephone','phone2','worktel'],
            'emailaddress':      ['email','emailaddress','email_address','emailaddr','emailadr'],
            'sendingapplication':['sendingapp','sourceapp','sendingsystem','sourcesystem','fromapp'],
            'sendingfacility':   ['sendingfacility','facility','sourcefacility','fromfacility','site'],
            'receivingapplication':['receivingapp','targetapp','destination','toapp'],
            'receivingfacility': ['receivingfacility','targetfacility','tofacility'],
            'messagecontrolid':  ['messageid','controlid','msgid','messagectrlid'],
            'versionid':         ['version','hl7version','versionid','ver'],
            'accountnumber':     ['accountno','accountnumber','account','acctno','acct'],
            'ssnumber':          ['ssn','socialsecurity','ssnnumber','ssnumber','ss_number','ssno','socialsecuritynumber'],
            'ssnnumber':         ['ssn','socialsecurity','ssnumber','ss_number','ssno'],
            'patientclass':      ['patientclass','class','visittype','encountertype'],
            'attendingdoctor':   ['attendingdoctor','attending','physician','doctor','primarydoctor','provider'],
            'suffix':            ['suffix','namesuffix','jr','sr'],
            'prefix':            ['prefix','salutation','title','dr','mr','mrs'],
            'race':              ['race','racecode'],
            'county':            ['county','district'],
            'maritalstatus':     ['maritalstatus','marital','civil','civilstatus']
        };

        rows.forEach(function(row){
            var inp=row.querySelector('.tf-client-input');
            if(!inp) return;
            var propm=row.dataset.propm;

            // Loop paths (contain [n]) — use ProPM path directly as client path pattern
            if(propm.indexOf('[n]')!==-1||propm.indexOf('[j]')!==-1||propm.indexOf('[i]')!==-1){
                inp.value=propm;
                window._clientPathMap[propm]=propm;
                return;
            }

            // Non-loop: try each part of ProPM path as tag name, most-specific first
            var parts=propm.split('/');
            var leaf=parts[parts.length-1].toLowerCase();
            var match=null;

            // 1) Exact tag name match on any ProPM path part
            for(var i=parts.length-1;i>=0;i--){
                if(tagMap[parts[i].toLowerCase()]){match=tagMap[parts[i].toLowerCase()];break;}
            }
            // 2) Alias lookup: does client XML have a known alias for this ProPM leaf?
            if(!match){
                var alts=xmlAliases[leaf]||[];
                for(var a=0;a<alts.length;a++){
                    if(tagMap[alts[a]]){match=tagMap[alts[a]];break;}
                }
            }
            // 3) Substring fuzzy: client tag contains leaf or leaf contains client tag
            if(!match){
                var keys=Object.keys(tagMap);
                for(var k=0;k<keys.length;k++){
                    if(keys[k].indexOf(leaf)!==-1||leaf.indexOf(keys[k])!==-1){
                        match=tagMap[keys[k]];break;
                    }
                }
            }
            if(match){
                inp.value=match;
                window._clientPathMap[propm]=match;
            }
        });

    } else if(text.trimStart().startsWith('MSH')){
        // ── HL7 v2 input: map segment.field → ProPM path ──────────────────
        // Build a lookup: segment name → field count (so we know the segment exists)
        // Also track non-empty fields for precise matching.
        var segData={};   // "MSH.3" → true (non-empty)
        var segExists={}; // "MSH" → true (segment present, even if some fields empty)
        var lines=text.split(/\r?\n/);
        lines.forEach(function(line){
            if(!line.trim()) return;
            var seg=line.substring(0,3);
            var fields=line.split('|');
            var offset=(seg==='MSH')?1:0;  // MSH.1=field sep so fields shift
            segExists[seg]=true;
            for(var f=1;f<fields.length;f++){
                // Mark all field positions present (even empty) so we can suggest the ref
                segData[seg+'.'+(f+offset)]=true;
            }
        });

        // ProPM-to-HL7-ref table (ProPM leaf → HL7 field ref to use as client path)
        var propm2hl7={
            // MSH — message header
            'SendingApplication':'MSH.3','SendingFacility':'MSH.4',
            'ReceivingApplication':'MSH.5','ReceivingFacility':'MSH.6',
            'DateTimeofMessage':'MSH.7','DateTime':'MSH.7',
            'Message':'MSH.9','SubMessage':'MSH.9','MessageType':'MSH.9',
            'MessageControlId':'MSH.10','ProcessingId':'MSH.11',
            'VersionId':'MSH.12',
            // PID — patient demographics
            'MedicalRecordNumber':'PID.3',
            'LastName':'PID.5','FirstName':'PID.5','MiddleName':'PID.5',
            'suffix':'PID.5','Prefix':'PID.5','Degree':'PID.5',
            'DateOfBirth':'PID.7','Gender':'PID.8','Sex':'PID.8',
            'StreetAddress1':'PID.11','City':'PID.11','State':'PID.11',
            'PostalCode':'PID.11','Country':'PID.11','County':'PID.11',
            'Number':'PID.13','HomePhone':'PID.13','WorkPhone':'PID.14',
            'EmailAddress':'PID.13','MaritalStatus':'PID.16',
            'AccountNumber':'PID.18','SSNumber':'PID.19','SSN':'PID.19',
            'EthnicityCode':'PID.22','EthnicityDesc':'PID.22',
            // PV1 — visit
            'PatientClass':'PV1.2','AssignedPatientLocation':'PV1.3',
            'AttendingDoctor':'PV1.7','ReferringDoctor':'PV1.8',
            'PCPCode':'PV1.9','AdmitDateTime':'PV1.44',
            // EVN
            'EventDateTime':'EVN.2',
            // Insurance IN1
            'PlanType':'IN1.15','DateofBirth':'IN1.26',
            'BillingStatus':'IN1.22','InsuredsSSNumber':'IN2.2',
            // Guarantor GT1
            'GuarantorCode':'GT1.2'
        };

        rows.forEach(function(row){
            var inp=row.querySelector('.tf-client-input');
            if(!inp) return;
            var propm=row.dataset.propm;
            // 1) The row's own standard HL7 field (e.g. SCH.1.1, AIP.3.2) is the right default for ANY message type.
            //    It lives in the target cell, or in the path cell when the direction is reversed.
            var tgtEl=row.querySelector('.tf-tgt');
            var cand=[tgtEl?tgtEl.textContent.trim():'', propm];
            var own=null;
            for(var ci=0;ci<cand.length&&!own;ci++){
                var mm=/^([A-Z][A-Z0-9]{2})(?:\[[^\]]*\])?\.(\d+(?:\.\d+)?)$/.exec(cand[ci]);
                if(mm && segExists[mm[1]]) own=mm[1]+'.'+mm[2];
            }
            if(own){
                inp.value=own;
                window._clientPathMap[propm]=own;
                return;
            }
            var leaf=propm.split('/').pop().replace(/\[.*?\]/g,'');
            var ref=propm2hl7[leaf];
            // Fill if: exact field has non-empty value OR the segment exists (empty field still mappable)
            if(ref){
                var seg=ref.split('.')[0];
                // Rows under Guarantor / Insurance / NextOfKin may only map from their own segments.
                // Without this, GT1/IN1 rows were filled with PID fields (same leaf name, e.g. DateOfBirth).
                var ctxSegs=null;
                if(/guarantor/i.test(propm)) ctxSegs=['GT1'];
                else if(/insurance|insured/i.test(propm)) ctxSegs=['IN1','IN2','IN3'];
                else if(/nextofkin|nk1/i.test(propm)) ctxSegs=['NK1'];
                if(ctxSegs && ctxSegs.indexOf(seg)===-1) return;
                if(segData[ref]||segExists[seg]){
                    inp.value=ref;
                    window._clientPathMap[propm]=ref;
                }
            }
        });

    } else {
        // ── JSON input: build key→jsonPath map by walking object ───────────
        var jsonObj=null;
        try{ jsonObj=JSON.parse(text); }catch(e){ return; }
        if(!jsonObj||typeof jsonObj!=='object') return;

        // Build flat map: key.toLowerCase() → dot-path  e.g. "patient.name.first" → "patient.name.first"
        var jsonMap={};
        (function walkJson(obj,path){
            if(!obj||typeof obj!=='object') return;
            if(Array.isArray(obj)){
                if(obj.length>0) walkJson(obj[0],path+'[0]');
                return;
            }
            Object.keys(obj).forEach(function(k){
                var p=path?path+'.'+k:k;
                jsonMap[k.toLowerCase()]=p;
                if(obj[k]&&typeof obj[k]==='object') walkJson(obj[k],p);
            });
        })(jsonObj,'');

        // Same alias table as XML
        var jsonAliases={
            'firstname':['givenname','given_name','fname','first','f_name','given'],
            'lastname':['familyname','family_name','lname','last','surname','family'],
            'middlename':['middlename','middle','mi'],
            'dateofbirth':['dob','birthdate','birth_date','bdate','birthdt'],
            'gender':['sex','administrativesex','gender','patientgender'],
            'medicalrecordnumber':['mrn','patientid','patient_id','memberid','record_id','id','pid'],
            'streetaddress1':['street','address','addressline1','addr','addr1','address1','line1'],
            'city':['city','municipality','town'],
            'state':['state','region','province'],
            'postalcode':['zip','zipcode','postalcode','postal_code','postcode'],
            'homephone':['homephone','phone','phonenumber','phone1','primaryphone','tel'],
            'workphone':['workphone','businessphone','officephone','phone2'],
            'emailaddress':['email','emailaddress','email_address'],
            'accountnumber':['accountno','accountnumber','account','acctno'],
            'ssnumber':['ssn','socialsecurity','ssnnumber','ss_number','ssno'],
            'ssnnumber':['ssn','socialsecurity','ssnumber','ss_number'],
            'attendingdoctor':['attendingdoctor','attending','physician','doctor','provider']
        };

        rows.forEach(function(row){
            var inp=row.querySelector('.tf-client-input');
            if(!inp) return;
            var propm=row.dataset.propm;
            if(propm.indexOf('[n]')!==-1||propm.indexOf('[j]')!==-1){
                inp.value=propm; window._clientPathMap[propm]=propm; return;
            }
            var parts=propm.split('/');
            var leaf=parts[parts.length-1].toLowerCase();
            var match=null;
            // 1) exact key match
            for(var i=parts.length-1;i>=0;i--){
                if(jsonMap[parts[i].toLowerCase()]){match=jsonMap[parts[i].toLowerCase()];break;}
            }
            // 2) alias
            if(!match){
                var alts=jsonAliases[leaf]||[];
                for(var a=0;a<alts.length;a++){if(jsonMap[alts[a]]){match=jsonMap[alts[a]];break;}}
            }
            // 3) fuzzy
            if(!match){
                var keys=Object.keys(jsonMap);
                for(var k=0;k<keys.length;k++){
                    if(keys[k].indexOf(leaf)!==-1||leaf.indexOf(keys[k])!==-1){match=jsonMap[keys[k]];break;}
                }
            }
            if(match){ inp.value=match; window._clientPathMap[propm]=match; }
        });
    }
}
function addMapping(){var list=document.getElementById('mapping-list');if(!list)return;var row=document.createElement('div');row.className='ch-mrow';row.innerHTML='<input type="text" class="mono-in" placeholder="XML source path"/><span style="color:var(--orange);font-weight:700;text-align:center">&rarr;</span><input type="text" placeholder="HL7/FHIR target" class="mono-in"/><input type="text" placeholder="Transform rule" style="font-size:.73rem"/><button type="button" class="ch-btn-del" onclick="this.closest(\'.ch-mrow\').remove();updCnt()">&times;</button>';list.appendChild(row);updCnt();}
function updCnt(){var c=document.getElementById('mapping-list'),b=document.getElementById('mapping-count');if(c&&b)b.textContent=c.querySelectorAll('.ch-mrow').length+' rows';}
function esc(s){return String(s||'').replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/"/g,'&quot;');}
function loadMsgTypeScript(){var ta=document.getElementById('tx-script');if(!ta)return;var s=MSG_SCRIPTS[curType];if(s)ta.value=s;}
function insertSeg(seg){var ta=document.getElementById('tx-script');if(!ta)return;var s=SEG_SEGMENTS[seg];if(!s)return;var p=ta.selectionStart||ta.value.length;ta.value=ta.value.substring(0,p)+'\n'+s+'\n'+ta.value.substring(p);ta.focus();}

/* Output format */
function swFmt(pill){
    if(!pill)return;
    var fmt=pill.dataset.fmt||'HL7v2';
    document.querySelectorAll('.tf-fmt-pill').forEach(function(p){p.classList.remove('on');});
    pill.classList.add('on');
    // BUG-FIX-ENUM-VAL: OutputFormat enum renders as integers (FHIRR4=0,HL7v2=1,JSON=2,SQL=3,XML=4).
    // Setting sel.value to the string name ("HL7v2") matches no <option> and blanks the field.
    var _fmtToInt={FHIRR4:0,HL7v2:1,JSON:2,SQL:3,XML:4};
    var sel=document.getElementById('out-fmt');
    if(sel){var iv=_fmtToInt[fmt];sel.value=(iv!==undefined?String(iv):fmt);}
    var names={HL7v2:'HL7 v2.x',FHIRR4:'FHIR R4 JSON',JSON:'Generic JSON',SQL:'SQL Script',XML:'XML'};
    var ol=document.getElementById('out-label');if(ol)ol.textContent='Output — '+(names[fmt]||fmt);
}
// TRF-12: label reflects actual input format \u2014 hl7* directions take HL7 v2 input, xml* take XML
function updateInputLabel(){var il=document.getElementById('ch-input-label');if(!il)return;il.textContent=curDir&&curDir.startsWith('hl7')?'\uD83D\uDCE5 Input \u2014 HL7 v2':'\uD83D\uDCE5 Input \u2014 XML';}

/* 4a. Sample — Bug23 fix: load HL7 v2 sample when direction is hl7* */
var HL7_SAMPLES={
    ADT:'MSH|^~\\&|CARECONNECT|CCTEST_HOSP|DEST|DEST|20240615120000||ADT^A08|CC-20240615-001|P|2.5.1\r\nEVN|A08|20240615120000\r\nPID|1||ZZ200002^^^CCTEST_HOSP^MR||Smith^John^A||19801215|M|||123 Main St^^Austin^TX^78701||5125559876\r\nPV1|1|O|||||||7801^Williams^Sarah^^^Dr.',
    DFT:'MSH|^~\\&|CARECONNECT|CCTEST_HOSP|DEST|DEST|20240615120000||DFT^P03|CC-DFT-001|P|2.5.1\r\nEVN|P03|20240615120000\r\nPID|1||ZZ200002^^^CCTEST_HOSP^MR||Smith^John||19801215|M\r\nPV1|1|O|||||||7801^Williams^Sarah^^^Dr.\r\nFT1|1||20240615|20240615|CG|99213|Office visit|1|150.00|150.00',
    SIU:'MSH|^~\\&|CARECONNECT|CCTEST_HOSP|DEST|DEST|20240615090000||SIU^S12|CC-SIU-001|P|2.5.1\r\nSCH|9001|9001|||||||ROUTINE^Routine Checkup|30|min|^^^20240615090000^^20240615093000|||||7801^Williams^Sarah^^^Dr.|||||Booked\r\nPID|1||ZZ200002^^^CCTEST_HOSP^MR||Smith^John||19801215|M',
    MFN:'MSH|^~\\&|CARECONNECT|CCTEST_HOSP|DEST|DEST|20240615120000||MFN^M02|CC-MFN-001|P|2.5.1\r\nMFI|STF||UPD|20240615||AL\r\nSTF|SMITH001|SMITH001^Smith^John|Smith^John|P|||M|A|100 Medical Dr^^New York^NY^10001|||212-5551234',
    ORU:'MSH|^~\\&|CARECONNECT|CCTEST_HOSP|DEST|DEST|20240615103000||ORU^R01|CC-ORU-001|P|2.5.1\r\nPID|1||ZZ200002^^^CCTEST_HOSP^MR||Smith^John||19801215|M\r\nOBR|1||CBC|CBC^Complete Blood Count|||20240615103000\r\nOBX|1|NM|WBC^White Blood Cell Count||7.5|10*3/uL|4.5-11.0|N|||F'
};
function loadSampleInput(){
    var inp=document.getElementById('tf-input')||document.getElementById('preview-input');
    if(!inp)return;
    // Bug23 fix: use HL7 v2 sample when direction is hl7→*
    if(curDir&&curDir.startsWith('hl7')){
        inp.value=HL7_SAMPLES[curType]||HL7_SAMPLES.ADT;
    } else {
        inp.value=MSG_SAMPLES[curType]||MSG_SAMPLES.ADT;
    }
    if(typeof autoDetect==='function')autoDetect();
}

/* 4b. File upload — accepts XML, HL7 v2, JSON */
function handleUpload(input){
    if(!input.files||!input.files[0])return;
    var fileName=input.files[0].name;
    var reader=new FileReader();
    reader.onload=function(e){
        var content=e.target.result.trim();
        // Load into the main textarea
        var inp=document.getElementById('tf-input')||document.getElementById('preview-input');
        if(inp) inp.value=content;
        // Show file info bar
        var info=document.getElementById('tf-file-info');
        if(info){info.textContent='✓ Loaded: '+fileName;info.style.display='';}
        // Show clear button
        var clr=document.getElementById('btn-clear');if(clr)clr.style.display='';
        // Auto-detect message type
        if(content.startsWith('MSH|')){
            var m=content.match(/MSH\|[^|]*\|[^|]*\|[^|]*\|[^|]*\|[^|]*\|[^|]*\|[^|]*\|([A-Z]+)\^/);
            if(m){var tb=document.querySelector('[data-type="'+m[1]+'"]');if(tb)selectMsgType(tb);}
        } else if(content.startsWith('<')){
            var mm=content.match(/<Message>([^<]+)<\/Message>/);
            if(mm){var tb=document.querySelector('[data-type="'+mm[1].trim()+'"]');if(tb)selectMsgType(tb);}
        }
        updateInputLabel();
        // Auto-detect format, update segment buttons, then auto-fill mappings
        if(typeof autoDetect==='function') autoDetect();
        setTimeout(function(){
            autoMapFields();
            if(typeof autoFillClientPaths==='function') autoFillClientPaths(content);
        }, 300);
    };
    reader.readAsText(input.files[0]);input.value='';
}

/* XML helpers */
function xget(xml,path){try{var doc=new DOMParser().parseFromString(xml,'text/xml');var parts=path.split('/'),cur=doc.documentElement;for(var i=0;i<parts.length;i++){if(!cur)return'';var m=parts[i].match(/^(.+)\[(\d+)\]$/);var tag=m?m[1]:parts[i],idx=m?parseInt(m[2])-1:0;var kids=[];for(var k=0;k<cur.children.length;k++)if(cur.children[k].tagName===tag)kids.push(cur.children[k]);if(!kids.length)return'';cur=kids[Math.min(idx,kids.length-1)];}return cur?cur.textContent.trim():'';}catch(e){return'';}}
function xall(xml,pp,tag){try{var doc=new DOMParser().parseFromString(xml,'text/xml');var cur=doc.documentElement;if(pp){pp.split('/').forEach(function(p){if(!cur)return;var kids=[];for(var k=0;k<cur.children.length;k++)if(cur.children[k].tagName===p)kids.push(cur.children[k]);cur=kids[0]||null;});}if(!cur)return[];var r=[];for(var k=0;k<cur.children.length;k++)if(cur.children[k].tagName===tag)r.push(cur.children[k]);return r;}catch(e){return[];}}
function nowTs(){return new Date().toISOString().replace(/[-:T.Z]/g,'').substring(0,14);}
function hl7D(d){return d.replace(/[^0-9]/g,'').substring(0,8);}

/* 3. Run live preview — produces real output from real input */
function runPreview(){
    var input=(document.getElementById('preview-input')||{value:''}).value.trim();
    // fallback to tf-input if preview-input not present (transformation page)
    if(!input){input=(document.getElementById('tf-input')||{value:''}).value.trim();}
    var outEl=document.getElementById('preview-output')||document.getElementById('tf-output');
    if(!outEl)return;
    if(!input){
        outEl.innerHTML='<span style="color:#FCA5A5">⚠ Paste XML or upload a file first, then click Run Transform.</span>';
        return;
    }
    /* BUG-017: Reject non-XML input — check it starts with '<' */
    if(!input.startsWith('<')&&!input.startsWith('MSH|')){
        outEl.innerHTML='<span style="color:#FCA5A5">⚠ Input must be XML (starts with &lt;) or HL7 v2 (starts with MSH|). Plain text, JSON and other formats are not supported.</span>';
        return;
    }
    /* BUG-018: Validate XML is well-formed before processing */
    if(input.startsWith('<')){
        try{
            var testDoc=new DOMParser().parseFromString(input,'text/xml');
            var parseErr=testDoc.getElementsByTagName('parsererror');
            if(parseErr.length){
                outEl.innerHTML='<span style="color:#FCA5A5">⚠ Malformed XML: '+esc(parseErr[0].textContent.substring(0,200))+'</span>';
                return;
            }
        }catch(xe){outEl.innerHTML='<span style="color:#FCA5A5">⚠ XML parse error: '+esc(xe.message)+'</span>';return;}
    }

    // Format comes from active pill — NEVER from the hidden select (may be stale)
    var fmtPill=document.querySelector('.tf-fmt-pill.on');
    var fmt=fmtPill?fmtPill.dataset.fmt:'HL7v2';

    // BUG-02-FIX: When input is raw HL7 v2 (pipe-delimited), the client-side xget()
    // helper cannot parse it as XML, so all DemographicEntity/... lookups return '' and
    // the Patient ID, name, and DOB are blank in the preview output.
    // Delegate to the server endpoint which runs the full Hl7v2ToXml + Hl7XmlNormalize
    // pipeline and returns correctly-populated output.
    if(input.startsWith('MSH|')){
        outEl.innerHTML='<span style="color:#9CA3AF;font-style:italic">Running HL7 v2 transform on server...</span>';
        // Map pill format to direction
        var hl7Dir=({FHIRR4:'hl72fhir',JSON:'hl72json',SQL:'hl72sql'})[fmt]||'hl72xml';
        var chIdEl=document.getElementById('ch-id-hidden')||document.querySelector('[name="ChannelId"]')||{value:'0'};
        var chId=parseInt(chIdEl.value||'0')||0;
        fetch('/Transformation/RunTransformation',{
            method:'POST',
            headers:{'Content-Type':'application/json','X-Requested-With':'XMLHttpRequest',
                'RequestVerificationToken':(document.querySelector('[name="__RequestVerificationToken"]')||{value:''}).value},
            body:JSON.stringify({RawInput:input,ChannelId:chId,Direction:hl7Dir,IsPreview:true,MessageType:curType})
        }).then(function(r){return r.json();}).then(function(d){
            if(d.success){
                outEl.textContent=d.output||'(no output)';
                if(d.ack)outEl.textContent+='\n\n// ACK:\n'+d.ack;
            }else{
                outEl.innerHTML='<span style="color:#FCA5A5">⚠ '+esc(d.errorMessage||d.error||'Transform failed')+'</span>';
                if(d.ack)outEl.innerHTML+='<br><br><span style="color:#9CA3AF;font-size:.85em">ACK: '+esc(d.ack)+'</span>';
            }
        }).catch(function(e){outEl.innerHTML='<span style="color:#FCA5A5">⚠ Request error: '+esc(e.message)+'</span>';});
        return;
    }
    /* BUG-032: Read configured HL7 version for MSH-12 */
    var hl7VerEl=document.querySelector('[name="HL7Version"]');
    var hl7VerMap={v23:'2.3',v24:'2.4',v251:'2.5.1',v26:'2.6',v3:'3.0'};
    var hl7Ver=hl7VerMap[(hl7VerEl||{}).value]||'2.3';

    // If direction encodes the output format, honour that over the pill (xml2* and hl72* directions)
    if(curDir==='xml2json'||curDir==='hl72json')fmt='JSON';
    if(curDir==='xml2sql' ||curDir==='hl72sql') fmt='SQL';
    if(curDir==='xml2fhir'||curDir==='hl72fhir')fmt='FHIRR4';
    if(curDir==='hl72xml') fmt='XML';

    var g=function(p){return xget(input,p);};
    var now=nowTs();
    var out='';
    try{
        if(fmt==='HL7v2'){
            var app=g('MessageHeader/SendingApplication')||'CareConnect';
            var fac=g('MessageHeader/SendingFacility')||'Facility';
            var cid=g('MessageHeader/MessageControlId')||('CC-'+now);
            var sub=g('MessageHeader/MessageType/SubMessage');
            if(curType==='ADT'){
                var dob=hl7D(g('DemographicEntity/Patient/Person/DateOfBirth'));
                var lines=['MSH|^~\\&|'+app+'|'+fac+'|CareConnect|CareConnect|'+now+'||ADT^'+(sub||'A08')+'|'+cid+'|P|'+hl7Ver,
                    'EVN|'+(sub||'A08')+'|'+now,
                    'PID|1||'+g('DemographicEntity/Patient/Account/AccountNumber')+'^^^'+fac+'^MR||'+g('DemographicEntity/Patient/Person/PersonName/LastName')+'^'+g('DemographicEntity/Patient/Person/PersonName/FirstName')+'^^^||'+dob+'|'+g('DemographicEntity/Patient/Person/Gender')+'|||'+g('DemographicEntity/Patient/Person/PersonAddress/StreetAddress1')+'^^'+g('DemographicEntity/Patient/Person/PersonAddress/City')+'^'+g('DemographicEntity/Patient/Person/PersonAddress/State')+'^'+g('DemographicEntity/Patient/Person/PersonAddress/PostalCode')+'||'+g('DemographicEntity/Patient/Person/PersonPhoneNumber/Number')+'|||||||'+g('DemographicEntity/Patient/Account/AccountNumber')+'||'+g('DemographicEntity/Patient/SSNumber'),
                    'PV1|1|'+(g('DemographicEntity/Patient/PatientClass')||'R')+'|||||||'+g('DemographicEntity/Provider/ProviderAccount/ProviderCode')+'^'+g('DemographicEntity/Provider/Person/PersonName/LastName')+'^'+g('DemographicEntity/Provider/Person/PersonName/FirstName')];
                xall(input,'IN','Insurance').forEach(function(ins,i){
                    function iv(t){var e=ins.getElementsByTagName(t);return e.length?e[0].textContent.trim():'';}
                    lines.push('IN1|'+(i+1)+'||'+iv('InsuranceCompanyCode')+'|'+iv('InsuranceCompanyName')+'|||||||||'+iv('PlanType')+'||||||||'+iv('RelationshiptoPatient')+'|||||'+iv('BillingStatus'));
                    if(iv('InsuredsSSNumber'))lines.push('IN2|'+(i+1)+'||'+iv('InsuredsSSNumber'));
                });
                var gt=g('Gurantor/GuarantorAccount/GuarantorCode');
                if(gt)lines.push('GT1|'+g('Gurantor/SetId')+'|'+gt+'|'+g('Gurantor/Person/PersonName/LastName')+'^'+g('Gurantor/Person/PersonName/FirstName')+'|||||||'+hl7D(g('Gurantor/Person/DateOfBirth'))+'|'+g('Gurantor/Person/Gender')+'|||'+g('Gurantor/SSNumber'));
                out=lines.join('\r\n');
            }else if(curType==='DFT'){
                var dob8=(g('DemographicEntity/Patient/Person/Dob')||hl7D(g('DemographicEntity/Patient/Person/DateOfBirth'))).substring(0,8);
                var fc=g('DemographicEntity/Provider/Facility/Code'),fn=g('DemographicEntity/Provider/Facility/Name');
                var lines=['MSH|^~\\&|'+app+'|'+fac+'|CareConnect|CareConnect|'+now+'||DFT^P03|'+cid+'|P|'+hl7Ver,
                    'PID|1||'+g('DemographicEntity/Patient/Account/AccountNumber')+'|||'+g('DemographicEntity/Patient/Person/PersonName/LastName')+'^'+g('DemographicEntity/Patient/Person/PersonName/FirstName')+'^^||'+dob8+'|'+g('DemographicEntity/Patient/Person/Gender')+'|||^^'+g('DemographicEntity/Patient/Person/PersonAddress/City')+'^'+g('DemographicEntity/Patient/Person/PersonAddress/State')+'^'+(g('DemographicEntity/Patient/Person/PersonAddress/PostalCode')||'78701'),
                    'PV1|1|'+(g('Billing/PatientClass')||'O')+'|'+fc+'^^^'+fn+'|||||||'+g('DemographicEntity/Provider/ProviderAccount/ProviderCode')+'^'+g('DemographicEntity/Provider/Person/PersonName/LastName')+'^'+g('DemographicEntity/Provider/Person/PersonName/FirstName')];
                try{Array.from(new DOMParser().parseFromString(input,'text/xml').querySelectorAll('Billing')).forEach(function(b,i){
                    function bv(t){var e=b.getElementsByTagName(t);return e.length?e[0].textContent.trim():'';}
                    var pd=bv('PostingDate').substring(0,8);
                    var diag=(bv('ICD9DiagnosisCodeIdentifier')&&bv('ICD10DiagnosisCodeIdentifier'))?bv('ICD9DiagnosisCodeIdentifier')+'^'+bv('ICD9DiagnosisCodeText')+'~'+bv('ICD10DiagnosisCodeIdentifier')+'^'+bv('ICD10DiagnosisCodeText'):'';
                    lines.push('FT1|'+(i+1)+'||'+pd+'|'+pd+'|'+bv('TransactionType')+'|'+bv('TransactionCode')+'|||'+bv('TransactionQuantity')+'|'+bv('TransactionAmount')+'|'+bv('UnitCharge')+'^1|||'+bv('InsuranceCode')+'||'+fc+'^^^'+fn+'|||'+g('DemographicEntity/Provider/ProviderAccount/ProviderCode')+'||'+diag+'||'+bv('ProcedureCode')+'|'+bv('ModifierCode'));
                });}catch(e){}
                out=lines.join('\r\n');
            }else if(curType==='SIU'){
                var dob=hl7D(g('DemographicEntity/Patient/Person/DateOfBirth'));
                out=['MSH|^~\\&|'+app+'|'+fac+'|CareConnect|CareConnect|'+now+'||SIU^'+(sub||'S12')+'|'+cid+'|P|'+hl7Ver,
                    'SCH|'+g('Appointment/AppointmentAccount/AccountNumber')+'|||||'+g('Appointment/AppointmentDescriptionCode')+'^'+g('Appointment/AppointmentDescription')+'|||||'+g('Appointment/Duration')+'^'+g('Appointment/AppointmentDateTime').replace(/[^0-9]/g,'')+'||||||||'+g('Appointment/AppointmentStatus'),
                    'PID|1||'+g('DemographicEntity/Patient/Account/AccountNumber')+'^^^'+fac+'^MR||'+g('DemographicEntity/Patient/Person/PersonName/LastName')+'^'+g('DemographicEntity/Patient/Person/PersonName/FirstName')+'||'+dob+'|'+g('DemographicEntity/Patient/Person/Gender'),
                    'AIG|1||'+g('Appointment/AppointmentScheduling/ProviderAccount/Id'),
                    'PV1|1|'+(g('DemographicEntity/Patient/PatientClass')||'O')+'|'+g('Appointment/AssignedNurseUnit')+'|||||||'+g('DemographicEntity/Provider/ProviderAccount/ProviderCode'),
                    'AIL|1||'+g('Appointment/FacilityCode')+'^'+g('Appointment/FacilityName'),
                    'AIP|1||'+g('DemographicEntity/Provider/ProviderAccount/ProviderCode')+'^'+g('DemographicEntity/Provider/Person/PersonName/LastName')+'^'+g('DemographicEntity/Provider/Person/PersonName/FirstName')
                ].join('\r\n');
            }else if(curType==='MFN'){
                var dob=hl7D(g('ReferringProvider/Person/DateOfBirth'));
                var ph=g('ReferringProvider/Person/PersonPhoneNumber/Number').split('-');
                out=['MSH|^~\\&|'+app+'|'+fac+'|CareConnect|CareConnect|'+now+'||MFN^M02|'+cid+'|P|'+hl7Ver,
                    'MFI|PRA||UPD|||AL',
                    'STF|'+g('ReferringProvider/ReferringProviderAccount/ReferringProviderCode')+'||'+g('ReferringProvider/Person/PersonName/LastName')+'^'+g('ReferringProvider/Person/PersonName/FirstName')+'||||'+g('ReferringProvider/Person/Gender')+'|'+dob+'|'+g('ReferringProvider/Person/Status')+'|'+g('ReferringProvider/Person/Department')+'|'+g('ReferringProvider/Person/Service')+'|'+(ph[0]||'')+'^WPN^'+(ph[0]||'')+'^'+(ph[1]||'')+'|'+g('ReferringProvider/Person/PersonAddress/StreetAddress1')+'^^'+g('ReferringProvider/Person/PersonAddress/City')+'^'+g('ReferringProvider/Person/PersonAddress/State')+'^'+g('ReferringProvider/Person/PersonAddress/PostalCode'),
                    'PRA|'+g('ReferringProvider/ReferringProviderAccount/ReferringProviderCode')+'|||||'
                ].join('\r\n');
            }else{
                var dob=hl7D(g('DemographicEntity/Patient/Person/DateOfBirth'));
                out=['MSH|^~\\&|'+app+'|'+fac+'|CareConnect|CareConnect|'+now+'||ORU^R01|'+cid+'|P|'+hl7Ver,
                    'PID|1||'+g('DemographicEntity/Patient/Account/AccountNumber')+'|||'+g('DemographicEntity/Patient/Person/PersonName/LastName')+'^'+g('DemographicEntity/Patient/Person/PersonName/FirstName')+'||'+dob+'|'+g('DemographicEntity/Patient/Person/Gender'),
                    'OBR|1||'+g('Observation/OrderedTest/TestCode')+'^'+g('Observation/OrderedTest/TestName')+'|||'+g('Observation/ObservationDateTime').replace(/[^0-9]/g,''),
                    'OBX|1|'+g('Observation/Result/ValueType')+'|'+g('Observation/Result/TestCode')+'||'+g('Observation/Result/ObservationValue')+'|'+g('Observation/Result/Units')+'|'+g('Observation/Result/ReferenceRange')+'|'+g('Observation/Result/AbnormalFlag')+'|||'+g('Observation/Result/ObservationStatus')
                ].join('\r\n');
            }
        }else if(fmt==='FHIRR4'){
            var acct=g('DemographicEntity/Patient/Account/AccountNumber');
            var dob=g('DemographicEntity/Patient/Person/DateOfBirth');
            var dFmt=dob.length===8?dob.substring(0,4)+'-'+dob.substring(4,6)+'-'+dob.substring(6):dob;
            var gen=g('DemographicEntity/Patient/Person/Gender');
            var fhirEntries=[
                {resource:{resourceType:'Patient',id:acct,
                    identifier:[{system:'urn:facility:'+g('MessageHeader/SendingFacility'),value:acct}],
                    name:[{use:'official',family:g('DemographicEntity/Patient/Person/PersonName/LastName'),given:[g('DemographicEntity/Patient/Person/PersonName/FirstName')].filter(Boolean)}],
                    gender:gen==='F'?'female':gen==='M'?'male':'unknown',birthDate:dFmt,
                    address:[{line:[g('DemographicEntity/Patient/Person/PersonAddress/StreetAddress1')],city:g('DemographicEntity/Patient/Person/PersonAddress/City'),state:g('DemographicEntity/Patient/Person/PersonAddress/State'),postalCode:g('DemographicEntity/Patient/Person/PersonAddress/PostalCode')}]
                },request:{method:'PUT',url:'Patient/'+acct}}
            ];
            if(curType==='ORU'){
                /* BUG-015: ORU must produce Observation + DiagnosticReport, not Encounter */
                var obsId='obs-'+acct+'-'+now;
                fhirEntries.push({resource:{resourceType:'Observation',id:obsId,status:g('Observation/Result/ObservationStatus')||'final',
                    code:{coding:[{code:g('Observation/Result/TestCode'),display:g('Observation/OrderedTest/TestName')}]},
                    subject:{reference:'Patient/'+acct},
                    valueQuantity:{value:parseFloat(g('Observation/Result/ObservationValue'))||0,unit:g('Observation/Result/Units')},
                    referenceRange:[{text:g('Observation/Result/ReferenceRange')}],
                    interpretation:[{text:g('Observation/Result/AbnormalFlag')}],
                    effectiveDateTime:new Date().toISOString()
                },request:{method:'POST',url:'Observation'}});
                fhirEntries.push({resource:{resourceType:'DiagnosticReport',status:'final',
                    code:{coding:[{code:g('Observation/OrderedTest/TestCode'),display:g('Observation/OrderedTest/TestName')}]},
                    subject:{reference:'Patient/'+acct},issued:new Date().toISOString(),
                    result:[{reference:'Observation/'+obsId}]
                },request:{method:'POST',url:'DiagnosticReport'}});
            }else if(curType==='DFT'){
                fhirEntries.push({resource:{resourceType:'Claim',status:'active',type:{coding:[{system:'http://terminology.hl7.org/CodeSystem/claim-type',code:'professional'}]},use:'claim',patient:{reference:'Patient/'+acct},created:new Date().toISOString()},request:{method:'POST',url:'Claim'}});
            }else if(curType==='SIU'){
                fhirEntries.push({resource:{resourceType:'Appointment',status:'booked',start:g('Appointment/AppointmentDateTime')||new Date().toISOString(),end:new Date(Date.now()+3600000).toISOString(),participant:[{actor:{reference:'Patient/'+acct},status:'accepted'}]},request:{method:'POST',url:'Appointment'}});
            }else if(curType==='MFN'){
                fhirEntries.push({resource:{resourceType:'Practitioner',id:g('ReferringProvider/ReferringProviderAccount/ReferringProviderCode'),name:[{family:g('ReferringProvider/Person/PersonName/LastName'),given:[g('ReferringProvider/Person/PersonName/FirstName')].filter(Boolean)}]},request:{method:'PUT',url:'Practitioner/'+g('ReferringProvider/ReferringProviderAccount/ReferringProviderCode')}});
            }else{
                fhirEntries.push({resource:{resourceType:'Encounter',status:'in-progress',class:{code:'IMP'},type:[{text:'ADT'}],subject:{reference:'Patient/'+acct},serviceProvider:{display:g('MessageHeader/SendingFacility')}},request:{method:'POST',url:'Encounter'}});
            }
            out=JSON.stringify({resourceType:'Bundle',type:'transaction',timestamp:new Date().toISOString(),entry:fhirEntries},null,2);
        }else if(fmt==='JSON'){
            out=JSON.stringify({
                messageType:curType,direction:curDir,
                sendingFacility:g('MessageHeader/SendingFacility'),
                messageControlId:g('MessageHeader/MessageControlId'),
                patient:{
                    mrn:g('DemographicEntity/Patient/Account/AccountNumber'),
                    lastName:g('DemographicEntity/Patient/Person/PersonName/LastName'),
                    firstName:g('DemographicEntity/Patient/Person/PersonName/FirstName'),
                    dob:g('DemographicEntity/Patient/Person/DateOfBirth'),
                    gender:g('DemographicEntity/Patient/Person/Gender'),
                    ssn:g('DemographicEntity/Patient/SSNumber'),
                    address:{
                        street:g('DemographicEntity/Patient/Person/PersonAddress/StreetAddress1'),
                        city:g('DemographicEntity/Patient/Person/PersonAddress/City'),
                        state:g('DemographicEntity/Patient/Person/PersonAddress/State'),
                        zip:g('DemographicEntity/Patient/Person/PersonAddress/PostalCode')
                    }
                },
                provider:{code:g('DemographicEntity/Provider/ProviderAccount/ProviderCode'),lastName:g('DemographicEntity/Provider/Person/PersonName/LastName')},
                processedAt:new Date().toISOString()
            },null,2);
        }else{
            // SQL
            var acct=g('DemographicEntity/Patient/Account/AccountNumber');
            var fac2=g('MessageHeader/SendingFacility');
            var q=function(s){return"'"+(s||'').replace(/'/g,"''")+"'";};
            var sqlLines=[
                '-- CareConnect SQL Transform: '+curType+' | Direction: '+curDir,
                '',
                'MERGE INTO patients AS target',
                'USING (VALUES ('+q(acct)+','+q(g('DemographicEntity/Patient/Person/PersonName/LastName'))+','+q(g('DemographicEntity/Patient/Person/PersonName/FirstName'))+','+q(g('DemographicEntity/Patient/Person/DateOfBirth'))+','+q(g('DemographicEntity/Patient/Person/Gender'))+','+q(fac2)+')) AS source(mrn,lname,fname,dob,gender,facility)',
                'ON target.mrn=source.mrn AND target.facility=source.facility',
                'WHEN MATCHED THEN',
                '  UPDATE SET lname=source.lname,fname=source.fname,dob=source.dob,updated_at=GETUTCDATE()',
                'WHEN NOT MATCHED THEN',
                '  INSERT(mrn,lname,fname,dob,gender,facility,created_at)',
                '  VALUES(source.mrn,source.lname,source.fname,source.dob,source.gender,source.facility,GETUTCDATE());'
            ];
            // BUG-016: type-specific SQL sections
            if(curType==='ADT'){
                // Insurance rows
                var ins=xall(input,'IN','Insurance');
                if(ins.length){
                    sqlLines.push('','-- Insurance (DELETE + INSERT)');
                    sqlLines.push('DELETE FROM patient_insurance WHERE mrn='+q(acct)+' AND facility='+q(fac2)+';');
                    var vals=ins.map(function(i){
                        function iv(t){var e=i.getElementsByTagName(t);return e.length?e[0].textContent.trim():'';}
                        return'  ('+q(acct)+','+q(fac2)+','+q(iv('InsuranceCompanyCode'))+','+q(iv('InsuranceCompanyName'))+','+q(iv('PlanType'))+','+q(iv('RelationshiptoPatient'))+')';
                    });
                    sqlLines.push('INSERT INTO patient_insurance(mrn,facility,ins_code,ins_name,plan_type,relationship)\nVALUES\n'+vals.join(',\n')+';');
                }
            }else if(curType==='SIU'){
                // Appointment MERGE
                var apptAcct=g('Appointment/AppointmentAccount/AccountNumber');
                var apptDt=g('Appointment/AppointmentDateTime');
                var apptStatus=g('Appointment/AppointmentStatus');
                sqlLines[0]='-- CareConnect SQL Transform: SIU (Appointment) | Direction: '+curDir;
                sqlLines.push('','MERGE INTO appointments AS target');
                sqlLines.push('USING (VALUES ('+q(apptAcct)+','+q(acct)+','+q(fac2)+','+q(apptDt)+','+q(apptStatus)+','+q(g('Appointment/AppointmentDescriptionCode'))+','+q(g('DemographicEntity/Provider/ProviderAccount/ProviderCode'))+')) AS source(appt_id,mrn,facility,appt_dt,status,type_code,provider_code)');
                sqlLines.push('ON target.appt_id=source.appt_id AND target.facility=source.facility');
                sqlLines.push('WHEN MATCHED THEN\n  UPDATE SET appt_dt=source.appt_dt,status=source.status,updated_at=GETUTCDATE()');
                sqlLines.push('WHEN NOT MATCHED THEN\n  INSERT(appt_id,mrn,facility,appt_dt,status,type_code,provider_code,created_at)\n  VALUES(source.appt_id,source.mrn,source.facility,source.appt_dt,source.status,source.type_code,source.provider_code,GETUTCDATE());');
            }else if(curType==='DFT'){
                // Billing transactions INSERT
                sqlLines[0]='-- CareConnect SQL Transform: DFT (Billing) | Direction: '+curDir;
                try{Array.from(new DOMParser().parseFromString(input,'text/xml').querySelectorAll('Billing')).forEach(function(b,i){
                    function bv(t){var e=b.getElementsByTagName(t);return e.length?e[0].textContent.trim():'';}
                    sqlLines.push('','-- Billing transaction '+(i+1));
                    sqlLines.push('INSERT INTO billing_transactions(mrn,facility,posting_date,trans_type,trans_code,quantity,amount,icd9,icd10,proc_code)');
                    sqlLines.push('VALUES('+q(acct)+','+q(fac2)+','+q(bv('PostingDate'))+','+q(bv('TransactionType'))+','+q(bv('TransactionCode'))+','+q(bv('TransactionQuantity'))+','+q(bv('TransactionAmount'))+','+q(bv('ICD9DiagnosisCodeIdentifier'))+','+q(bv('ICD10DiagnosisCodeIdentifier'))+','+q(bv('ProcedureCode'))+');');
                });}catch(e){}
            }else if(curType==='MFN'){
                // Provider MERGE
                var provCode=g('ReferringProvider/ReferringProviderAccount/ReferringProviderCode');
                sqlLines[0]='-- CareConnect SQL Transform: MFN (Provider) | Direction: '+curDir;
                sqlLines.push('','MERGE INTO providers AS target');
                sqlLines.push('USING (VALUES ('+q(provCode)+','+q(g('ReferringProvider/Person/PersonName/LastName'))+','+q(g('ReferringProvider/Person/PersonName/FirstName'))+','+q(fac2)+','+q(g('ReferringProvider/Person/Department'))+','+q(g('ReferringProvider/Person/Status'))+')) AS source(provider_code,lname,fname,facility,department,status)');
                sqlLines.push('ON target.provider_code=source.provider_code AND target.facility=source.facility');
                sqlLines.push('WHEN MATCHED THEN\n  UPDATE SET lname=source.lname,fname=source.fname,department=source.department,status=source.status,updated_at=GETUTCDATE()');
                sqlLines.push('WHEN NOT MATCHED THEN\n  INSERT(provider_code,lname,fname,facility,department,status,created_at)\n  VALUES(source.provider_code,source.lname,source.fname,source.facility,source.department,source.status,GETUTCDATE());');
            }else if(curType==='ORU'){
                // Observation INSERT
                sqlLines[0]='-- CareConnect SQL Transform: ORU (Observation) | Direction: '+curDir;
                sqlLines.push('','INSERT INTO observations(mrn,facility,test_code,test_name,obs_value,units,ref_range,abnormal_flag,obs_status,obs_dt,created_at)');
                sqlLines.push('VALUES('+q(acct)+','+q(fac2)+','+q(g('Observation/Result/TestCode'))+','+q(g('Observation/OrderedTest/TestName'))+','+q(g('Observation/Result/ObservationValue'))+','+q(g('Observation/Result/Units'))+','+q(g('Observation/Result/ReferenceRange'))+','+q(g('Observation/Result/AbnormalFlag'))+','+q(g('Observation/Result/ObservationStatus'))+','+q(g('Observation/ObservationDateTime'))+',GETUTCDATE());');
            }
            out=sqlLines.join('\n');
        }
        outEl.textContent=out;
        outEl.style.color='#E2E8F0';
    }catch(e){
        outEl.textContent='Error: '+e.message;
        outEl.style.color='#FCA5A5';
    }
    var names={HL7v2:'HL7 v2.x',FHIRR4:'FHIR R4 JSON',JSON:'Generic JSON',SQL:'SQL Script'};
    var ol=document.getElementById('out-label');
    if(ol)ol.textContent='Output \u2014 '+(names[fmt]||fmt);
}

function initForm(){
    onSrcProto();updateScore();renderSegChips();loadMsgTypeMappings();loadMsgTypeScript();drawRetry();
    // BUG-FIX-OUT-FMT: Restore saved OutputFormat from the hidden <select> (server-rendered for Edit).
    // The <select> value is an INTEGER (enum: FHIRR4=0, HL7v2=1, JSON=2, SQL=3).
    // Map it back to the string key so we can highlight the correct pill.
    var _fmtSel=document.getElementById('out-fmt');
    var _rawVal=_fmtSel?_fmtSel.value:'1'; // default HL7v2=1
    var _intToFmt={'0':'FHIRR4','1':'HL7v2','2':'JSON','3':'SQL','4':'XML'};
    // Also accept string names in case the select was already written by prior code
    var _knownNames={FHIRR4:1,HL7v2:1,JSON:1,SQL:1,XML:1};
    var _savedFmt=_knownNames[_rawVal]?_rawVal:(_intToFmt[_rawVal]||'HL7v2');
    // Sync pill highlight to saved format without touching the hidden select value
    document.querySelectorAll('.tf-fmt-pill').forEach(function(p){p.classList.remove('on');});
    var _matchPill=document.querySelector('.tf-fmt-pill[data-fmt="'+_savedFmt+'"]');
    if(_matchPill)_matchPill.classList.add('on');
    // Also sync curDir JS variable to the saved Direction hidden field if present (Edit page)
    var _dirSel=document.querySelector('select[name="Direction"],input[name="Direction"]');
    if(_dirSel&&_dirSel.value){
        curDir=_dirSel.value;
        // Highlight the matching direction button
        document.querySelectorAll('#dir-btns .tf-dir-btn').forEach(function(b){b.classList.toggle('on',b.dataset.dir===curDir);});
    }
    // Update output label to match saved format
    var _names={HL7v2:'HL7 v2.x',FHIRR4:'FHIR R4 JSON',JSON:'Generic JSON',SQL:'SQL Script',XML:'XML'};
    var _ol=document.getElementById('out-label');
    if(_ol)_ol.textContent='Output — '+(_names[_savedFmt]||_savedFmt);
}
/* ═══════════════════════════════════════════════════════════════════
   CHANNEL TEMPLATE PRESETS
   Each preset auto-fills Source Connector, Destination Connector,
   Input Format and Transformation Direction so the whole pipeline
   (inbound transport + format → mapping → outbound transport + format)
   is wired up with one click.
   ═══════════════════════════════════════════════════════════════════ */
var PRESETS = {
    // HL7 v2 arrives on an HTTP port → transforms to FHIR R4 → posts to a URL
    hl7_http_fhir: {
        title:       'HL7 v2 via HTTP Port → FHIR R4 to URL',
        description: 'Clients POST raw HL7 v2 messages to the configured HTTP port. The engine transforms each message to a FHIR R4 Bundle and forwards it to the destination URL.',
        source: {
            protocol:   '2',           // HttpPost enum value
            host:       '127.0.0.1',
            port:       '8080',
            showFolder: false
        },
        dest: {
            protocol:   '2',           // HttpPost
            url:        'https://fhir.example.com/api/ingest'
        },
        transform: {
            direction:  'hl72fhir',
            outputFmt:  'FHIRR4'
        }
    },
    // HL7 v2 files dropped in a folder → transforms to FHIR R4 → written to outbound folder
    hl7_folder_fhir: {
        title:       'HL7 v2 via Folder → FHIR R4 to Folder',
        description: 'Drop .hl7 files into the inbound folder. The engine polls, transforms each to FHIR R4 JSON, and writes the output to the outbound folder.',
        source: {
            protocol:   '6',           // FolderWatch enum value
            host:       '',
            port:       '',
            showFolder: true,
            inboundPath: 'C:\\CareConnect\\Inbound\\HL7'
        },
        dest: {
            protocol:   '6',           // FolderWatch
            url:        ''
        },
        transform: {
            direction:  'hl72fhir',
            outputFmt:  'FHIRR4'
        }
    },
    // XML files dropped in a folder → transforms to HL7 v2 → written to outbound folder
    xml_folder_hl7: {
        title:       'XML via Folder → HL7 v2 to Folder',
        description: 'Drop XML files into the inbound folder. The engine transforms each to HL7 v2 pipe-delimited format and writes output to the outbound folder.',
        source: {
            protocol:   '6',           // FolderWatch
            host:       '',
            port:       '',
            showFolder: true,
            inboundPath: 'C:\\CareConnect\\Inbound\\XML'
        },
        dest: {
            protocol:   '6',           // FolderWatch
            url:        ''
        },
        transform: {
            direction:  'xml2hl7',
            outputFmt:  'HL7v2'
        }
    },
    // HL7 v2 arrives on an HTTP port → transforms to JSON → posts to a REST URL
    hl7_http_json: {
        title:       'HL7 v2 via HTTP Port → JSON to URL',
        description: 'Clients POST raw HL7 v2 messages to the configured HTTP port. The engine converts each message to a generic JSON payload and forwards it to the destination REST endpoint.',
        source: {
            protocol:   '2',           // HttpPost
            host:       '127.0.0.1',
            port:       '8080',
            showFolder: false
        },
        dest: {
            protocol:   '2',           // HttpPost
            url:        'https://api.example.com/hl7/intake'
        },
        transform: {
            direction:  'hl72json',
            outputFmt:  'JSON'
        }
    },
    // XML arrives on an HTTP port → transforms to FHIR R4 → posts to a URL
    xml_http_fhir: {
        title:       'XML via HTTP Port → FHIR R4 to URL',
        description: 'Clients POST XML payloads to the configured HTTP port. The engine transforms each to a FHIR R4 Bundle and forwards it to the destination URL.',
        source: {
            protocol:   '2',           // HttpPost
            host:       '127.0.0.1',
            port:       '8080',
            showFolder: false
        },
        dest: {
            protocol:   '2',           // HttpPost
            url:        'https://fhir.example.com/api/ingest'
        },
        transform: {
            direction:  'xml2fhir',
            outputFmt:  'FHIRR4'
        }
    },
    // HL7 v2 files dropped in folder → SQL output written to folder
    hl7_folder_sql: {
        title:       'HL7 v2 via Folder → SQL to Folder',
        description: 'Drop .hl7 files into the inbound folder. The engine transforms each to SQL MERGE/INSERT statements and writes them to the outbound folder for direct DB import.',
        source: {
            protocol:   '6',           // FolderWatch
            host:       '',
            port:       '',
            showFolder: true,
            inboundPath: 'C:\\CareConnect\\Inbound\\HL7'
        },
        dest: {
            protocol:   '6',           // FolderWatch
            url:        ''
        },
        transform: {
            direction:  'hl72sql',
            outputFmt:  'SQL'
        }
    }
};

var _activePreset = null;

function applyPreset(key) {
    var p = PRESETS[key];
    if (!p) return;
    _activePreset = key;

    // ── 1. Source Connector fields ───────────────────────────────
    var srcProto = document.getElementById('srcProto');
    if (srcProto) {
        var wantP = String(p.source.protocol);
        for (var oi = 0; oi < srcProto.options.length; oi++) {
            if (srcProto.options[oi].text.trim() === wantP || srcProto.options[oi].value === wantP) { srcProto.selectedIndex = oi; break; }
        }
        onSrcProto();
    }

    var srcHost = document.querySelector('[name="SourceHost"]');
    if (srcHost) srcHost.value = p.source.host;

    var srcPort = document.getElementById('srcPort');
    if (srcPort) srcPort.value = p.source.port;

    // Show/hide folder panel depending on preset
    var folderOpts = document.getElementById('folder-opts');
    if (folderOpts) folderOpts.style.display = p.source.showFolder ? 'block' : 'none';

    if (p.source.showFolder && p.source.inboundPath) {
        var inbPath = document.querySelector('[name="InboundFolderPath"]');
        if (inbPath) inbPath.value = p.source.inboundPath;
    }

    // ── 2. Destination Connector fields ─────────────────────────
    var destProto = document.querySelector('[name="DestProtocol"]');
    if (destProto) destProto.value = p.dest.protocol;

    var destUrl = document.querySelector('[name="DestinationUrl"]');
    if (destUrl) destUrl.value = p.dest.url;

    // ── 3. Transformation direction + output format ──────────────
    // Set hidden Direction field if present
    var dirField = document.querySelector('select[name="Direction"],input[name="Direction"]');
    if (dirField) dirField.value = p.transform.direction;
    curDir = p.transform.direction;

    // Highlight the direction button in the Transformation tab
    document.querySelectorAll('#dir-btns .tf-dir-btn').forEach(function(b) {
        b.classList.toggle('on', b.dataset.dir === curDir);
    });

    // Set output format pill
    document.querySelectorAll('.tf-fmt-pill').forEach(function(pill) {
        pill.classList.toggle('on', pill.dataset.fmt === p.transform.outputFmt);
    });

    // Sync the hidden out-fmt select (integer enum: FHIRR4=0, HL7v2=1, JSON=2, SQL=3, XML=4)
    var fmtMap = { FHIRR4:'0', HL7v2:'1', JSON:'2', SQL:'3', XML:'4' };
    var outFmtSel = document.getElementById('out-fmt');
    if (outFmtSel) outFmtSel.value = fmtMap[p.transform.outputFmt] || '1';

    // Update output label
    var outNames = { HL7v2:'HL7 v2.x', FHIRR4:'FHIR R4 JSON', JSON:'Generic JSON', SQL:'SQL Script', XML:'XML' };
    var ol = document.getElementById('out-label');
    if (ol) ol.textContent = 'Output \u2014 ' + (outNames[p.transform.outputFmt] || p.transform.outputFmt);

    // ── 4. Update input label to reflect direction ───────────────
    if (typeof updateInputLabel === 'function') updateInputLabel();

    // ── 5. Highlight the active preset button ────────────────────
    document.querySelectorAll('.preset-btn').forEach(function(btn) {
        btn.classList.toggle('active', btn.getAttribute('onclick') === 'applyPreset(\'' + key + '\')');
    });

    // ── 6. Show banner ───────────────────────────────────────────
    var banner = document.getElementById('preset-banner');
    var bannerTitle = document.getElementById('preset-banner-title');
    var bannerDesc  = document.getElementById('preset-banner-desc');
    if (banner) {
        if (bannerTitle) bannerTitle.textContent = '\u2713 Template applied: ' + p.title;
        if (bannerDesc)  bannerDesc.textContent  = p.description;
        banner.style.display = 'block';
    }
}

function clearPreset() {
    _activePreset = null;
    document.querySelectorAll('.preset-btn').forEach(function(b) { b.classList.remove('active'); });
    var banner = document.getElementById('preset-banner');
    if (banner) banner.style.display = 'none';
}

/* Only run channel form init when the form tabs are present on the page */
if(document.querySelector('.chtab-btn')) {
    if(document.readyState==='loading'){document.addEventListener('DOMContentLoaded',initForm);}else{initForm();}
}

/* Bug 9 fix: Auto-save wizard state to sessionStorage so a page reload (e.g. after
   session expiry redirect back) can restore field values.  Uses a key based on the
   form action URL so create/edit pages don't share state. */
(function(){
    var form = document.querySelector('form.channel-form, form[id="channel-form"], form[action*="Channel"]');
    if (!form) return;
    var key = 'cc_wiz_' + (form.action || window.location.pathname);

    // Restore saved values on page load
    try {
        var saved = JSON.parse(sessionStorage.getItem(key) || 'null');
        if (saved) {
            Object.keys(saved).forEach(function(name) {
                var el = form.querySelector('[name="'+name+'"]');
                if (!el) return;
                if (el.type === 'checkbox') el.checked = saved[name];
                else el.value = saved[name];
            });
        }
    } catch(e){}

    // Save on every input change
    function saveWizard() {
        try {
            var data = {};
            form.querySelectorAll('input,select,textarea').forEach(function(el) {
                if (!el.name) return;
                data[el.name] = el.type === 'checkbox' ? el.checked : el.value;
            });
            sessionStorage.setItem(key, JSON.stringify(data));
        } catch(e){}
    }
    form.addEventListener('input', saveWizard);
    form.addEventListener('change', saveWizard);

    // Clear on successful submit
    form.addEventListener('submit', function() {
        try { sessionStorage.removeItem(key); } catch(e){}
    });
})();

/* ── Destination connector: show the right options for the chosen protocol ── */
(function(){
    function apply(){
        var sel=document.querySelector('[name="DestProtocol"]');
        var url=document.querySelector('[name="DestinationUrl"]');
        if(!sel||!url)return;
        var o=sel.options[sel.selectedIndex];
        var p=((o&&o.text)||sel.value||'').trim();
        var file=document.getElementById('file-dest-opts');
        var hint=document.getElementById('file-dest-hint');
        var creds=document.getElementById('sftp-dest-creds');
        var mllp=document.getElementById('mllp-dest-opts');
        var isFolder=p==='FolderWatch', isSftp=p==='Sftp', isMllp=p==='MLLP';
        if(file)file.style.display=(isFolder||isSftp)?'block':'none';
        if(creds)creds.style.display=isSftp?'block':'none';
        if(mllp)mllp.style.display=isMllp?'block':'none';
        if(isFolder){
            url.placeholder='C:\\HL7\\outbound';
            if(hint)hint.innerHTML='Each transformed message is written as a new file in this <strong>folder</strong> (a full path on a local drive or network share). The folder is created if missing.';
        }else if(isSftp){
            url.placeholder='sftp://sftp.partner.com:22/hl7/outbound';
            if(hint)hint.innerHTML='Each transformed message is uploaded as a new file to this <strong>SFTP folder</strong>. Use <code>sftp://host:port/folder</code>.';
        }else if(isMllp){
            url.placeholder='203.0.113.10:6661';
        }else{
            url.placeholder='https://fhir.server.io/api';
        }
    }
    function init(){
        var sel=document.querySelector('[name="DestProtocol"]');
        if(sel)sel.addEventListener('change',apply);
        apply();
    }
    if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',init);else init();
})();


/* ── Connection tests (source + destination) gate the Next button on channel creation ── */
window.ccTest=window.ccTest||{src:false,dst:false};
function testSource(){
    var el=document.getElementById('src-test-result');if(!el)return;
    function v(n){var e=document.querySelector('[name="'+n+'"]');return e?e.value:'';}
    var proto=srcProtoName()||'MLLP';
    var body={protocol:proto,host:v('SourceHost'),port:parseInt(v('SourcePort'))||0,
        useTls:!!(document.querySelector('[name="MllpUseTls"]')||{}).checked,certPath:v('MllpCertPath'),
        inboundFolder:v('InboundFolderPath'),
        sftpHost:v('SftpHost'),sftpPort:parseInt(v('SftpPort'))||22,sftpUser:v('SftpUser'),sftpPassword:v('SftpPassword'),
        sftpPrivateKey:v('SftpPrivateKey'),sftpInboundPath:v('SftpInboundPath'),sftpHostKey:v('SftpHostKey'),
        httpUrl:v('HttpSourceUrl'),httpToken:v('SourceHttpAuthToken')};
    var idEl=document.querySelector('[name="Id"]');
    if(idEl&&parseInt(idEl.value)>0)body.channelId=parseInt(idEl.value);
    el.style.color='var(--muted)';el.textContent='Testing\u2026';
    var tok=document.querySelector('input[name="__RequestVerificationToken"]');
    var headers={'Content-Type':'application/json'};
    if(tok)headers['RequestVerificationToken']=tok.value;
    fetch('/Channel/TestSource',{method:'POST',headers:headers,body:JSON.stringify(body)})
        .then(function(r){return r.json();})
        .then(function(d){el.style.color=d.ok?'var(--green)':'var(--red)';el.textContent=d.message||'No response';window.ccTest.src=!!d.ok;})
        .catch(function(err){el.style.color='var(--red)';el.textContent='\u2717 Network error: '+err.message;window.ccTest.src=false;});
}
/* Live socket self-test: server opens a real MLLP connection to this channel's port and sends 3 sample ADT messages. */
function sendMllpTest(){
    var el=document.getElementById('mllp-test-result');if(!el)return;
    var proto=srcProtoName()||'MLLP';
    if(proto!=='MLLP'){el.style.color='var(--red)';el.textContent='\u2717 This test is only for MLLP sources.';return;}
    var port=parseInt((document.querySelector('[name="SourcePort"]')||{}).value)||0;
    if(port<1||port>65535){el.style.color='var(--red)';el.textContent='\u2717 Enter a valid source port first.';return;}
    el.style.color='var(--muted)';el.textContent='Sending 3 test messages\u2026';
    fetch('/api/mllp/run-tests?host=127.0.0.1&port='+port,{method:'POST',credentials:'same-origin'})
        .then(function(r){if(!r.ok)throw new Error('HTTP '+r.status);return r.json();})
        .then(function(d){
            var res=d.results||[],ok=res.filter(function(x){return x.passed;}).length;
            if(ok===res.length&&res.length>0){
                el.style.color='var(--green)';
                el.textContent='\u2713 '+ok+' of '+res.length+' acknowledged (AA) on port '+d.port+'.';
            }else{
                var bad=res.filter(function(x){return !x.passed;})[0];
                el.style.color='var(--red)';
                el.textContent='\u2717 '+ok+' of '+res.length+' acknowledged. '+(bad?bad.test+': '+bad.ack:'No result')+' (Is the channel Active?)';
            }
        })
        .catch(function(err){el.style.color='var(--red)';el.textContent='\u2717 '+err.message;});
}
(function(){
    /* Changing anything in a connector invalidates its earlier test result. */
    function watch(anchorSel,key,resultId){
        var a=document.querySelector(anchorSel);if(!a)return;
        var sec=a.closest('.ch-sec');if(!sec)return;
        function reset(){
            window.ccTest[key]=false;
            var r=document.getElementById(resultId);
            if(r&&r.textContent){r.style.color='var(--muted)';r.textContent='Changed \u2014 test again.';}
        }
        sec.addEventListener('input',reset);
        sec.addEventListener('change',reset);
    }
    function init(){watch('#srcProto','src','src-test-result');watch('[name="DestProtocol"]','dst','conn-result');}
    if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',init);else init();
})();

/* ── Private / public awareness + run schedule ─────────────────────────── */
(function(){
    function q(n){return document.querySelector('[name="'+n+'"]');}
    function val(n){var e=q(n);return e?(e.value||'').trim():'';}
    function hostOnly(s){
        s=(s||'').trim();if(!s)return '';
        s=s.replace(/^[a-z][a-z0-9+.-]*:\/\//i,'');           // scheme
        s=s.split('/')[0].split('?')[0];                        // path
        if(s.indexOf('@')>=0)s=s.split('@').pop();             // user@
        if(s.charAt(0)==='['){var e=s.indexOf(']');return e>0?s.substring(1,e):s;}
        var c=s.lastIndexOf(':');if(c>0&&s.indexOf(':')===c)s=s.substring(0,c); // host:port (not bare IPv6)
        return s;
    }
    /* returns 'any' | 'local' | 'private' | 'public' | '' */
    function scope(h){
        if(!h)return '';
        var l=h.toLowerCase();
        if(l==='0.0.0.0'||l==='::')return 'any';
        if(l==='localhost'||l==='::1'||/^127\./.test(l))return 'local';
        var m=l.match(/^(\d+)\.(\d+)\.(\d+)\.(\d+)$/);
        if(m){var a=+m[1],b=+m[2];
            if(a===10||(a===172&&b>=16&&b<=31)||(a===192&&b===168)||(a===169&&b===254)||(a===100&&b>=64&&b<=127))return 'private';
            return 'public';}
        if(l.indexOf(':')>=0)return /^(fc|fd|fe80)/.test(l)?'private':'public';   // IPv6
        if(l.indexOf('.')<0||/\.(local|lan|internal|corp|home)$/.test(l))return 'private'; // single-label / internal names
        return 'public';
    }
    function badge(s){
        return s==='public'?'<strong style="color:var(--amber,#b45309)">&#x1F310; Public internet</strong>'
              :s==='private'?'<strong style="color:var(--green)">&#x1F512; Private network</strong>'
              :s==='local'?'<strong style="color:var(--green)">&#x1F4BB; This machine</strong>'
              :s==='any'?'<strong style="color:var(--amber,#b45309)">&#x1F4E1; All network interfaces</strong>':'';
    }
    function srcName(){var e=document.getElementById('srcProto');return e&&e.selectedIndex>=0?(e.options[e.selectedIndex].text||'').replace(/\s/g,''):'';}
    function show(id,html){var e=document.getElementById(id);if(!e)return;e.style.display=html?'block':'none';e.innerHTML=html||'';}

    function refreshSource(){
        var p=srcName(), host='', html='', pub=false;
        if(p==='Sftp'){host=val('SftpHost');}
        else if(p==='HttpGet'){host=hostOnly(val('HttpSourceUrl'));}
        else if(p==='MLLP'||p==='HttpPost'){host=val('SourceHost');}
        var s=scope(host);
        if(p==='Sftp'&&s){
            pub=s==='public';
            html=badge(s)+' &mdash; '+(pub
              ?'a public SFTP server. Keep it safe: pin the <strong>host key</strong> (run <em>Test source</em>, paste the SHA256 fingerprint), prefer a <strong>private key</strong> login, and make sure this server may reach it outbound on port '+(val('SftpPort')||'22')+'.'
              :'a server on your own network. No firewall change is needed if CareConnect can reach it. Pinning the host key is still recommended.');
        }else if((p==='MLLP')&&s){
            pub=(s==='public'||s==='any');
            html=badge(s)+' &mdash; '+(s==='any'
              ?'CareConnect listens on <strong>every</strong> network card of this server. If the port is forwarded from the internet, anyone can reach it &mdash; turn on <strong>TLS</strong> and the <strong>allowed sender IPs</strong> below.'
              :s==='public'
              ?'CareConnect will listen only on this public IP. It must be an address that belongs to this server. Open the port in your firewall and turn on <strong>TLS</strong> and <strong>allowed sender IPs</strong>.'
              :'CareConnect listens only on this private address &mdash; reachable from your LAN or VPN, not from the internet.');
        }else if(p==='HttpGet'&&s){
            pub=s==='public';
            html=badge(s)+' &mdash; '+(pub?'a URL on the public internet. Use <strong>https://</strong> and an access token. This server needs outbound internet access to it.':'a URL on your own network.');
        }else if(p==='HttpPost'&&s){
            pub=(s==='public'||s==='any');
            html=badge(s)+' &mdash; the HTTP listener binds all interfaces on this port; restrict it with a firewall or VPN and put TLS in front of it for patient data.';
        }else if(p==='FolderWatch'||p==='FilePolling'){
            html='&#x1F4C1; Local or network-share folder &mdash; the path must be inside an allowed folder root on this server.';
        }
        show('src-scope',html);
        // MLLP: show the hint on the listen-IP field; open the safeguards box when public
        var h=document.getElementById('srcHostHint');
        if(h)h.textContent=p==='MLLP'?'IP address to listen on. 0.0.0.0 = every network card; a specific IP = only that card (private or public).':'';
        var sg=document.getElementById('mllp-safeguards');
        if(sg)sg.style.borderColor=pub&&p==='MLLP'?'var(--amber,#b45309)':'';
    }
    function refreshDest(){
        var url=val('DestinationUrl'), pe=q('DestProtocol');
        var p=pe&&pe.selectedIndex>=0?(pe.options[pe.selectedIndex].text||'').replace(/\s/g,''):'';
        if(!url){show('dst-scope','');return;}
        var isPath=/^[a-z]:[\\/]/i.test(url)||url.charAt(0)==='/'||url.indexOf('\\\\')===0;
        if(isPath){show('dst-scope','&#x1F4C1; Folder on this server or a network share. It must be inside an allowed folder root.');return;}
        var s=scope(hostOnly(url)), html='';
        if(!s){show('dst-scope','');return;}
        var pub=s==='public';
        if(p==='MLLP'||/^[^/]+:\d+$/.test(url)&&p!=='Sftp'&&p!=='HttpPost'&&p!=='HttpGet')
            html=badge(s)+' &mdash; MLLP to <code>host:port</code>. '+(pub?'This crosses the public internet: tick <strong>Send over TLS</strong> so patient data is encrypted, then run <em>Test destination</em> to check the handshake.':'Plain MLLP is acceptable inside your private network; TLS is still recommended.');
        else if(p==='Sftp'||/^sftp:/i.test(url))
            html=badge(s)+' &mdash; SFTP upload. '+(pub?'Pin the <strong>host key</strong> and prefer a <strong>private key</strong>; allow outbound port 22 (or the port in the URL).':'Files are uploaded to a server on your own network.');
        else
            html=badge(s)+' &mdash; '+(/^https:/i.test(url)?'HTTPS endpoint.':(pub?'<strong>Plain HTTP over the internet is not encrypted</strong> &mdash; use an <code>https://</code> URL for patient data.':'HTTP endpoint on your own network.'));
        show('dst-scope',html);
    }
    function refreshSchedule(){
        var p=srcName();
        var poll=(p==='Sftp'||p==='FolderWatch'||p==='FilePolling'||p==='HttpGet');
        var so=document.getElementById('sched-opts'), ln=document.getElementById('listen-note');
        if(so)so.style.display=poll?'block':'none';
        if(ln)ln.style.display=(p==='MLLP'||p==='HttpPost')?'block':'none';
        // Only the visible schedule posts a value
        var hid=document.getElementById('sched-secs');if(hid)hid.disabled=!poll&&false;
    }
    function syncSecs(){
        var v=document.getElementById('sched-val'),u=document.getElementById('sched-unit'),h=document.getElementById('sched-secs');
        if(!v||!u||!h)return;
        var n=Math.max(1,parseInt(v.value,10)||1)*parseInt(u.value,10);
        n=Math.min(86400,Math.max(1,n));h.value=n;
        var t=document.getElementById('sched-hint');
        if(t)t.textContent='Every '+(n%3600===0?n/3600+' hour(s)':n%60===0?n/60+' minute(s)':n+' second(s)')+', the engine checks the source, downloads new files, transforms them and writes the result. Allowed: 1 second to 24 hours.';
    }
    function loadSecs(){
        var h=document.getElementById('sched-secs'),v=document.getElementById('sched-val'),u=document.getElementById('sched-unit');
        if(!h||!v||!u)return;
        var n=parseInt(h.value,10)||5, unit=n%3600===0?3600:n%60===0?60:1;
        u.value=String(unit);v.value=Math.max(1,Math.round(n/unit));syncSecs();
    }
    function refreshAll(){refreshSource();refreshDest();refreshSchedule();}
    function init(){
        loadSecs();
        ['sched-val','sched-unit'].forEach(function(id){var e=document.getElementById(id);if(e){e.addEventListener('input',syncSecs);e.addEventListener('change',syncSecs);}});
        ['SourceHost','SftpHost','SftpPort','HttpSourceUrl','DestinationUrl','DestProtocol','SourceProtocol'].forEach(function(n){
            var e=q(n);if(e){e.addEventListener('input',refreshAll);e.addEventListener('change',refreshAll);}});
        var sp=document.getElementById('srcProto');if(sp)sp.addEventListener('change',refreshAll);
        refreshAll();
    }
    if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',init);else init();
})();

/* ── HTTP: source and destination behave differently ───────────────────── */
(function(){
    function q(n){return document.querySelector('[name="'+n+'"]');}
    function sName(){var e=document.getElementById('srcProto');return e&&e.selectedIndex>=0?(e.options[e.selectedIndex].text||'').replace(/\s/g,''):'';}
    function dName(){var e=q('DestProtocol');return e&&e.selectedIndex>=0?(e.options[e.selectedIndex].text||'').replace(/\s/g,''):'';}
    function set(id,prop,v){var e=document.getElementById(id);if(e)e.style[prop]=v;}
    function txt(id,h){var e=document.getElementById(id);if(e)e.innerHTML=h;}
    function applySource(){
        var p=sName(), post=p==='HttpPost', get=p==='HttpGet';
        set('http-src-opts','display',(post||get)?'block':'none');
        set('http-src-url-row','display',get?'block':'none');
        set('http-src-param-row','display',post?'block':'none');
        set('src-listen-block','display',get||p==='Sftp'||p==='FolderWatch'||p==='FilePolling'?'none':'');
        set('http-bind-warn','display',post?'block':'none');
        if(post){
            txt('http-src-note','&#x1F4E5; <strong>HTTP POST &mdash; CareConnect waits for messages.</strong> The sender POSTs to <code>http://&lt;Listen Host&gt;:&lt;Listen Port&gt;/</code>. The message can be the raw <strong>body</strong>, a <strong>form field / query parameter</strong>, or an uploaded <strong>file</strong> &mdash; all three are accepted.');
            txt('http-src-token-lbl','Access token senders must present');
            txt('http-src-token-hint','Optional but recommended on any public address. Senders send <code>Authorization: Bearer &lt;token&gt;</code> or <code>X-API-Key: &lt;token&gt;</code>; others get 401.');
        }else if(get){
            txt('http-src-note','&#x1F4E5; <strong>HTTP GET &mdash; CareConnect goes and fetches.</strong> Enter the partner\'s URL and how often to check it. No port is opened on this server.');
            txt('http-src-token-lbl','Access token to send');
            txt('http-src-token-hint','Optional. Sent to the partner\'s URL as <code>Authorization: Bearer &lt;token&gt;</code>.');
        }
    }
    function applyDest(){
        var p=dName(), post=p==='HttpPost', get=p==='HttpGet';
        set('http-dest-opts','display',(post||get)?'block':'none');
        set('http-dest-mode-row','display',post?'':'none');
        if(post)txt('http-dest-note','&#x1F4E4; <strong>HTTP POST &mdash; CareConnect sends.</strong> Choose how the receiver wants the message: as the request <strong>body</strong>, as a <strong>form parameter</strong>, or as an <strong>uploaded file</strong>.');
        if(get)txt('http-dest-note','&#x1F4E4; <strong>HTTP GET &mdash; CareConnect calls the URL</strong> with the message in the query string (<code>?message=&hellip;</code>). Only suitable for short messages; use POST for anything large.');
        var m=q('DestHttpBodyMode'),h=document.getElementById('http-dest-param-hint');
        if(h)h.textContent=get?'Query-string parameter name (default: message).':(m&&m.value==='File'?'Name of the file field (default: file).':(m&&m.value==='Parameter'?'Name of the form field (default: message).':'Not used when the message is sent as the body.'));
    }
    function init(){
        var sp=document.getElementById('srcProto');if(sp)sp.addEventListener('change',applySource);
        var dp=q('DestProtocol');if(dp)dp.addEventListener('change',applyDest);
        var dm=q('DestHttpBodyMode');if(dm)dm.addEventListener('change',applyDest);
        applySource();applyDest();
        // Authentication kind -> header name (token value stays in its own field)
        var kind=document.getElementById('http-auth-kind'),hdr=q('DestHttpAuthHeader');
        function showKind(){
            if(!kind||!hdr)return;
            var row=document.getElementById('http-auth-header-row'),h=document.getElementById('http-auth-hint');
            if(kind.value==='bearer')hdr.value='Authorization';
            else if(kind.value==='apikey')hdr.value='X-API-Key';
            else if(kind.value==='none'){hdr.value='';}
            if(row)row.style.display=kind.value==='custom'?'block':'none';
            if(h)h.textContent=kind.value==='none'?'No authentication header is sent.':kind.value==='bearer'?'Sent as Authorization: Bearer <token>.':kind.value==='apikey'?'Sent as X-API-Key: <key>.':'Sent in the header named above, value exactly as typed.';
        }
        if(kind&&hdr){
            var cur=(hdr.value||'').trim().toLowerCase();
            kind.value=cur===''?'none':cur==='authorization'?'bearer':cur==='x-api-key'?'apikey':'custom';
            var row0=document.getElementById('http-auth-header-row');if(row0)row0.style.display=kind.value==='custom'?'block':'none';
            kind.addEventListener('change',showKind);
        }
    }
    if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',init);else init();
})();
