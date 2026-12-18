// CareConnect — Custom Message Builder JS
// Kept as a plain .js file so Razor never parses template literals or @ signs.

// ── State ─────────────────────────────────────────────────────────────────
var fields = [];
var transforms = [];
var fieldIdCounter = 0;

// mappingModal state
var _mappingFieldId = null;

const FIELD_TYPES = ['string','number','decimal','boolean','date','datetime','array','object'];

// ── Init ──────────────────────────────────────────────────────────────────
document.addEventListener('DOMContentLoaded', function() {
    loadSampleSchema('billing');
    onTransportChange(document.getElementById('mb-transport').value);
});

// ── Transport change ──────────────────────────────────────────────────────
function resetConnStatus() {
    var c = document.getElementById('conn-status');
    if (c) { c.innerHTML = '&#x26AA; Not tested'; c.style.color = 'var(--muted)'; }
}
document.addEventListener('DOMContentLoaded', function () {
    ['mb-host', 'mb-port'].forEach(function (id) {
        var e = document.getElementById(id);
        if (e) e.addEventListener('input', resetConnStatus);
    });
});
function onTransportChange(val) {
    resetConnStatus();
    var portGrp  = document.getElementById('port-group');
    var hostInput = document.getElementById('mb-host');
    if (val === 'PORT_TCP' || val === 'PORT_UDP') {
        portGrp.style.display = '';
        hostInput.placeholder = 'hostname or IP address';
        if (hostInput.value.startsWith('https://')) hostInput.value = 'localhost';
    } else if (val === 'FILE') {
        portGrp.style.display = 'none';
        hostInput.placeholder = '/path/to/drop/folder or sftp://host/path';
        hostInput.value = '/data/jobs/inbound';
    } else if (val === 'AMQP') {
        portGrp.style.display = '';
        document.getElementById('mb-port').value = '5672';
        hostInput.placeholder = 'amqp://user:pass@host/vhost  or queue name';
        hostInput.value = 'amqp://localhost/jobs';
    } else if (val === 'KAFKA') {
        portGrp.style.display = '';
        document.getElementById('mb-port').value = '9092';
        hostInput.placeholder = 'broker-host:9092 topic-name';
        hostInput.value = 'localhost:9092';
    } else {
        portGrp.style.display = 'none';
        hostInput.placeholder = 'https://api.client.internal/jobs/receive';
        if (!hostInput.value.startsWith('https://') && !hostInput.value.startsWith('http://'))
            hostInput.value = 'https://api.client.internal/jobs/receive';
    }
}

function onAuthChange(val) {
    document.getElementById('auth-token-group').style.display = (val === 'none') ? 'none' : '';
}

// ── Sample schemas ────────────────────────────────────────────────────────
function loadSampleSchema(type) {
    fields = [];
    transforms = [];
    if (type === 'billing') {
        document.getElementById('mb-schema-name').value = 'BillingJob-v1';
        document.getElementById('mb-desc').value = 'Nightly billing extract job';
        document.getElementById('db-table').value = 'BillingTransactions';
        addFieldData('JobId',        'string',  'BJ-20251027-001', 'JobId',          '', true);
        addFieldData('FacilityCode', 'string',  'FAC001',          'FacilityCode',   '', true);
        addFieldData('AccountNumber','string',  'ACC-123456',      'AccountNumber',  '', true);
        addFieldData('PostingDate',  'date',    '2025-10-27',      'PostingDate',    '', true);
        addFieldData('ProcedureCode','string',  '99213',           'ProcedureCode',  '', false);
        addFieldData('Amount',       'decimal', '250.00',          'TransactionAmt', '', true);
        addFieldData('InsuranceCode','string',  'BC001',           'InsuranceCode',  '', false);
        addFieldData('Status',       'string',  'PENDING',         'Status',         '', true);
        addFieldData('Notes',        'string',  '',                'Notes',          '', false);
    } else if (type === 'patient') {
        document.getElementById('mb-schema-name').value = 'PatientSync-v1';
        document.getElementById('mb-desc').value = 'Patient demographic sync job';
        document.getElementById('db-table').value = 'Patients';
        addFieldData('PatientId',    'string',  'PAT-98765',  'PatientId',   '', true);
        addFieldData('LastName',     'string',  'Smith',      'LastName',    '', true);
        addFieldData('FirstName',    'string',  'John',       'FirstName',   '', true);
        addFieldData('DateOfBirth',  'date',    '1980-05-15', 'DateOfBirth', '', true);
        addFieldData('Gender',       'string',  'M',          'Gender',      '', false);
        addFieldData('Phone',        'string',  '555-1234',   'Phone',       '', false);
        addFieldData('Email',        'string',  'j@example.com', 'Email',    '', false);
        addFieldData('FacilityCode', 'string',  'FAC001',     'FacilityCode','', true);
        addFieldData('ActiveFlag',   'boolean', 'true',       'IsActive',   '', true);
    } else if (type === 'lab') {
        document.getElementById('mb-schema-name').value = 'LabResult-v1';
        document.getElementById('mb-desc').value = 'Lab result inbound job';
        document.getElementById('db-table').value = 'LabResults';
        addFieldData('OrderId',       'string',  'ORD-55512',  'OrderId',       '', true);
        addFieldData('PatientId',     'string',  'PAT-98765',  'PatientId',     '', true);
        addFieldData('TestCode',      'string',  'GLU',        'TestCode',      '', true);
        addFieldData('TestName',      'string',  'Glucose',    'TestName',      '', false);
        addFieldData('ResultValue',   'decimal', '95.0',       'ResultValue',   '', true);
        addFieldData('Units',         'string',  'mg/dL',      'Units',         '', false);
        addFieldData('ReferenceRange','string',  '70-99',      'ReferenceRange','', false);
        addFieldData('AbnormalFlag',  'string',  'N',          'AbnormalFlag',  '', false);
        addFieldData('ResultDateTime','datetime','2025-10-27T14:30:00', 'ResultDateTime', '', true);
        addFieldData('Status',        'string',  'FINAL',      'Status',        '', true);
    }
    renderFields();
    refreshPayload();
    renderMappingReview();
}

// ── Field data: now includes dbTable override per field ───────────────────
// addFieldData(name, type, sample, dbCol, dbTable, required)
function addFieldData(name, type, sample, dbCol, dbTable, required) {
    fields.push({
        id: ++fieldIdCounter,
        name: name,
        type: type,
        sample: sample,
        dbCol: dbCol || '',
        dbTable: dbTable || '',   // empty = use default table from #db-table
        required: !!required
    });
}

// ── Add / remove field ────────────────────────────────────────────────────
function addField() {
    fields.push({ id: ++fieldIdCounter, name: 'Field' + (fields.length + 1), type: 'string', sample: '', dbCol: '', dbTable: '', required: false });
    renderFields();
    refreshPayload();
    renderMappingReview();
}

function addGroup() {
    fields.push({ id: ++fieldIdCounter, isGroup: true, name: 'Group Name', children: [] });
    renderFields();
}

function removeField(id) {
    fields = fields.filter(function(f) { return f.id !== id; });
    renderFields();
    refreshPayload();
    renderMappingReview();
}

// ── Validation of the field list ──────────────────────────────────────────
var _COL_RE = /^[A-Za-z_][A-Za-z0-9_ ]{0,127}$/;
function fieldIssues(f, all) {
    var r = {};
    var nm = (f.name || '').trim();
    if (!nm) r.name = 'Field name is required';
    else if (all.some(function (o) { return o !== f && !o.isGroup && (o.name || '').trim().toLowerCase() === nm.toLowerCase(); })) r.name = 'Duplicate field name';
    var col = (f.dbCol || '').trim();
    if (col && !_COL_RE.test(col)) r.col = 'Column names use letters, digits and underscore, and start with a letter or underscore';
    else if (col && all.some(function (o) { return o !== f && !o.isGroup && (o.dbCol || '').trim().toLowerCase() === col.toLowerCase() && (o.dbTable || '') === (f.dbTable || ''); })) r.col = 'Another field already uses this column';
    else if (f.required && !col) r.col = 'Required field needs a DB column';
    var tb = (f.dbTable || '').trim();
    if (tb && !/^[A-Za-z_][A-Za-z0-9_ ]*(\.[A-Za-z_][A-Za-z0-9_ ]*)?$/.test(tb)) r.table = 'Table name is not valid';
    var s = (f.sample === undefined || f.sample === null) ? '' : String(f.sample).trim();
    if (s !== '') {
        if ((f.type === 'number' || f.type === 'decimal') && isNaN(Number(s))) r.sample = 'Sample is not a number';
        else if (f.type === 'boolean' && !/^(true|false|1|0|yes|no)$/i.test(s)) r.sample = 'Sample should be true or false';
        else if ((f.type === 'date' || f.type === 'datetime') && isNaN(Date.parse(s))) r.sample = 'Sample is not a valid date';
    }
    return r;
}
function allFieldProblems() {
    var real = fields.filter(function (f) { return !f.isGroup; }), out = [];
    real.forEach(function (f) { var r = fieldIssues(f, fields); Object.keys(r).forEach(function (k) { out.push((f.name || '(blank)') + ': ' + r[k]); }); });
    if (!real.length) out.push('Add at least one field');
    return out;
}
function _bad(msg) { return msg ? ' class="fld-bad" title="' + esc(msg) + '"' : ''; }

function fieldChanged(id, prop, val) {
    var f = fields.find(function(x) { return x.id === id; });
    if (f) {
        f[prop] = (prop === 'required') ? (val === 'true' || val === true) : val;
        renderFields();
        refreshPayload();
        renderMappingReview();
    }
}

// ── Render field list ─────────────────────────────────────────────────────
function renderFields() {
    var list = document.getElementById('field-list');
    if (fields.length === 0) {
        list.innerHTML = '<div style="padding:18px 14px;text-align:center;color:var(--muted);font-size:.82rem">No fields yet — click <strong>+ Add Field</strong> or load a sample schema</div>';
        return;
    }
    var defaultTable = (document.getElementById('db-table') || {}).value || '';
    var html = '';
    fields.forEach(function(f) {
        if (f.isGroup) {
            html += '<div class="group-header">'
                  + '<span>&#x25B6;</span>'
                  + '<input type="text" value="' + esc(f.name) + '" onchange="fieldChanged(' + f.id + ',\'name\',this.value)"'
                  + ' style="font-weight:700;color:var(--blue);border:none;background:transparent;font-size:.8rem;flex:1"/>'
                  + '<button class="mb-btn-xs-sec" onclick="removeField(' + f.id + ')" style="margin-left:auto">&#x2715;</button>'
                  + '</div>';
        } else {
            var typeOpts = '';
            FIELD_TYPES.forEach(function(t) {
                typeOpts += '<option value="' + t + '"' + (f.type === t ? ' selected' : '') + '>' + t + '</option>';
            });
            var reqSelected  = f.required  ? ' selected' : '';
            var reqNSelected = !f.required ? ' selected' : '';

            // Mapping indicator: green dot if dbCol set, red dot if required & not set
            var mapped = !!(f.dbCol && f.dbCol.trim());
            var needsMap = f.required && !mapped;
            var dot = needsMap
                ? '<span title="Required field — mapping not set" style="color:#c0392b;font-size:.85rem;cursor:pointer" onclick="openMappingModal(' + f.id + ')">&#x26A0;</span>'
                : (mapped
                    ? '<span title="Mapped: ' + esc(f.dbCol) + (f.dbTable ? ' → ' + esc(f.dbTable) : ' → ' + esc(defaultTable)) + '" style="color:#1a8754;font-size:.85rem;cursor:pointer" onclick="openMappingModal(' + f.id + ')">&#x2713;</span>'
                    : '<span title="No mapping set" style="color:var(--muted);cursor:pointer" onclick="openMappingModal(' + f.id + ')">&#x2014;</span>');

            var iss = fieldIssues(f, fields);
            html += '<div class="field-row">'
                  + '<input type="text"' + _bad(iss.name) + ' value="' + esc(f.name) + '" placeholder="fieldName"'
                  + ' onchange="fieldChanged(' + f.id + ',\'name\',this.value)"/>'
                  + '<select onchange="fieldChanged(' + f.id + ',\'type\',this.value)">' + typeOpts + '</select>'
                  + '<input type="text"' + _bad(iss.sample) + ' value="' + esc(f.sample) + '" placeholder="sample / test value"'
                  + ' onchange="fieldChanged(' + f.id + ',\'sample\',this.value)"/>'
                  // Compact inline mapping: col@table with open-modal icon
                  + '<div style="display:flex;align-items:center;gap:4px">'
                  +   dot
                  +   '<input type="text"' + _bad(iss.col) + ' value="' + esc(f.dbCol) + '" placeholder="ColumnName"'
                  +   ' onchange="fieldChanged(' + f.id + ',\'dbCol\',this.value)" title="DB column name" style="flex:1;min-width:0"/>'
                  +   '<span style="color:var(--muted);font-size:.7rem">@</span>'
                  +   '<input type="text"' + _bad(iss.table) + ' value="' + esc(f.dbTable) + '" placeholder="' + esc(defaultTable || 'DefaultTable') + '"'
                  +   ' onchange="fieldChanged(' + f.id + ',\'dbTable\',this.value)" title="Target table (blank = default)" style="width:90px"/>'
                  + '</div>'
                  + '<select onchange="fieldChanged(' + f.id + ',\'required\',this.value)">'
                  + '<option value="true"' + reqSelected + '>Yes</option>'
                  + '<option value="false"' + reqNSelected + '>No</option>'
                  + '</select>'
                  + '<button onclick="removeField(' + f.id + ')" title="Remove field"'
                  + ' style="border:none;background:none;cursor:pointer;color:var(--muted);font-size:1rem;padding:2px 5px">&#x2715;</button>'
                  + '</div>';
        }
    });
    var probs = allFieldProblems();
    var banner = document.getElementById('field-problems');
    if (banner) {
        banner.style.display = probs.length ? 'block' : 'none';
        banner.innerHTML = probs.length ? '&#x26A0; ' + probs.length + ' problem' + (probs.length > 1 ? 's' : '') + ' to fix: ' + probs.slice(0, 3).map(esc).join('; ') + (probs.length > 3 ? '; &hellip;' : '') : '';
    }
    list.innerHTML = html;
}

// ── Mapping review panel ──────────────────────────────────────────────────
// Shows a compact table of all field→column→table mappings; unmapped required fields highlighted.
function renderMappingReview() {
    var panel = document.getElementById('mapping-review-body');
    if (!panel) return;
    var defaultTable = (document.getElementById('db-table') || {}).value || '(default table)';
    var realFields = fields.filter(function(f) { return !f.isGroup; });
    if (realFields.length === 0) {
        panel.innerHTML = '<div style="color:var(--muted);font-size:.79rem;padding:6px 0">No fields defined.</div>';
        return;
    }
    var html = '<table style="width:100%;min-width:430px;border-collapse:collapse;font-size:.76rem">'
             + '<thead><tr style="background:var(--bg2);color:var(--muted);font-size:.7rem;text-transform:uppercase">'
             + '<th style="padding:5px 8px;text-align:left;border-bottom:1px solid var(--border)">Source Field</th>'
             + '<th style="padding:5px 8px;text-align:left;border-bottom:1px solid var(--border)">Type</th>'
             + '<th style="padding:5px 8px;text-align:left;border-bottom:1px solid var(--border)">DB Column</th>'
             + '<th style="padding:5px 8px;text-align:left;border-bottom:1px solid var(--border)">Target Table</th>'
             + '<th style="padding:5px 8px;text-align:left;border-bottom:1px solid var(--border)">Req</th>'
             + '<th style="padding:5px 4px;text-align:left;border-bottom:1px solid var(--border)"></th>'
             + '</tr></thead><tbody>';
    realFields.forEach(function(f) {
        var col   = f.dbCol   && f.dbCol.trim()   ? f.dbCol   : '';
        var tbl   = f.dbTable && f.dbTable.trim() ? f.dbTable : defaultTable;
        var isMissing = f.required && !col;
        var rowStyle = isMissing ? 'background:#fff3cd' : '';
        var colCell  = col
            ? '<span style="font-family:var(--mono);color:#1a8754">' + esc(col) + '</span>'
            : '<span style="color:#c0392b;font-weight:600">⚠ not set</span>';
        html += '<tr style="border-bottom:1px solid var(--border);' + rowStyle + '">'
              + '<td style="padding:5px 8px;font-weight:600">' + esc(f.name) + '</td>'
              + '<td style="padding:5px 8px;color:var(--muted)">' + esc(f.type) + '</td>'
              + '<td style="padding:5px 8px">' + colCell + '</td>'
              + '<td style="padding:5px 8px;font-family:var(--mono);font-size:.72rem;color:var(--muted)">' + esc(tbl) + '</td>'
              + '<td style="padding:5px 8px">' + (f.required ? '&#x2714;' : '') + '</td>'
              + '<td style="padding:5px 4px"><button class="mb-btn-xs-sec" style="padding:2px 7px;font-size:.7rem" onclick="openMappingModal(' + f.id + ')">Edit</button></td>'
              + '</tr>';
    });
    html += '</tbody></table>';
    panel.innerHTML = html;
}

// ── Mapping modal ─────────────────────────────────────────────────────────
function openMappingModal(fieldId) {
    var f = fields.find(function(x) { return x.id === fieldId; });
    if (!f || f.isGroup) return;
    _mappingFieldId = fieldId;
    var defaultTable = (document.getElementById('db-table') || {}).value || '';
    document.getElementById('map-field-name').textContent = f.name;
    document.getElementById('map-col').value   = f.dbCol   || '';
    document.getElementById('map-table').value = f.dbTable || '';
    document.getElementById('map-table').placeholder = defaultTable || 'leave blank to use default';
    document.getElementById('map-nullable').value = f.required ? 'NOT NULL' : 'NULL';
    document.getElementById('map-modal').style.display = 'flex';
    document.getElementById('map-col').focus();
}

function saveMappingModal() {
    if (_mappingFieldId === null) return;
    var f = fields.find(function(x) { return x.id === _mappingFieldId; });
    if (f) {
        f.dbCol   = document.getElementById('map-col').value.trim();
        f.dbTable = document.getElementById('map-table').value.trim();
        var nullable = document.getElementById('map-nullable').value;
        // Sync required from nullable choice
        f.required = (nullable === 'NOT NULL');
    }
    closeMappingModal();
    renderFields();
    refreshPayload();
    renderMappingReview();
}

function closeMappingModal() {
    document.getElementById('map-modal').style.display = 'none';
    _mappingFieldId = null;
}

// ── Payload preview ───────────────────────────────────────────────────────
function refreshPayload() {
    var fmt = document.getElementById('payload-fmt').value;
    var payload = '';
    var realFields = fields.filter(function(f) { return !f.isGroup; });

    if (fmt === 'json') {
        // BUG-MB01: jobId must be a generated job identifier, never the user's email
        var schemaName = document.getElementById('mb-schema-name').value || 'custom';
        var autoJobId = schemaName.replace(/[^A-Za-z0-9]/g,'-').toUpperCase() + '-' + Date.now();
        var obj = {
            _meta: {
                jobId:   autoJobId,
                schema:  schemaName,
                sentAt:  new Date().toISOString()
            }
        };
        realFields.forEach(function(f) {
            // BUG-MB02: decimal/number fields must be numbers, not strings
            var val = f.sample !== '' && f.sample !== undefined ? f.sample : typePlaceholder(f.type);
            if ((f.type === 'decimal' || f.type === 'number') && typeof val === 'string') {
                var n = parseFloat(val);
                val = isNaN(n) ? val : n;
            }
            if (f.type === 'boolean' && typeof val === 'string') { var lv = val.toLowerCase(); if (lv === 'true' || lv === 'false') val = (lv === 'true'); }
            obj[f.name] = val;
        });
        payload = JSON.stringify(obj, null, 2);
    } else if (fmt === 'flat') {
        var header = realFields.map(function(f) { return f.name; }).join('~');
        var row    = realFields.map(function(f) { return f.sample || ''; }).join('~');
        payload = header + '\n' + row;
    } else if (fmt === 'xml') {
        var schema = document.getElementById('mb-schema-name').value || 'Message';
        payload = '<?xml version="1.0" encoding="UTF-8"?>\n<' + schema + '>\n';
        realFields.forEach(function(f) {
            payload += '  <' + f.name + '>' + esc(f.sample || typePlaceholder(f.type)) + '</' + f.name + '>\n';
        });
        payload += '</' + schema + '>';
    } else if (fmt === 'csv') {
        payload = realFields.map(function(f) { return '"' + f.name + '"'; }).join(',') + '\n'
                + realFields.map(function(f) { return '"' + (f.sample || '') + '"'; }).join(',');
    }

    document.getElementById('payload-preview').textContent = payload;
    document.getElementById('payload-size').textContent = new Blob([payload]).size + ' bytes';
    document.getElementById('payload-field-count').textContent = realFields.length;
}

function typePlaceholder(type) {
    switch (type) {
        case 'number':  return 0;
        case 'decimal': return 0.00;  // BUG-MB02: must be a number, not string
        case 'boolean': return false;
        case 'date':    return new Date().toISOString().split('T')[0];
        case 'datetime':return new Date().toISOString();
        case 'array':   return [];
        case 'object':  return {};
        default:        return '';
    }
}

// ── SQL Generation — now uses per-field dbCol+dbTable mapping ─────────────
function generateDdl() {
    var defaultTable = document.getElementById('db-table').value || 'JobMessages';
    var engine       = (document.getElementById('db-engine') || {}).value || 'SQL Server';
    var realFields   = fields.filter(function(f) { return !f.isGroup; });
    var typeMap = {
        string: 'NVARCHAR(500)', number: 'INT', decimal: 'DECIMAL(18,4)',
        boolean: 'BIT', date: 'DATE', datetime: 'DATETIME2',
        array: 'NVARCHAR(MAX)', object: 'NVARCHAR(MAX)'
    };
    // Group fields by their target table (use per-field dbTable or defaultTable)
    var tableMap = {};
    realFields.forEach(function(f) {
        var tbl = (f.dbTable && f.dbTable.trim()) ? f.dbTable.trim() : defaultTable;
        if (!tableMap[tbl]) tableMap[tbl] = [];
        tableMap[tbl].push(f);
    });

    var ddl = '';
    Object.keys(tableMap).forEach(function(tbl) {
        var cols = tableMap[tbl];
        var colLines = cols.map(function(f) {
            var colName = (f.dbCol && f.dbCol.trim()) ? f.dbCol.trim() : f.name;
            var t = typeMap[f.type] || 'NVARCHAR(500)';
            return '    [' + colName + '] ' + t + (f.required ? ' NOT NULL' : ' NULL');
        }).join(',\n');
        ddl += 'CREATE TABLE [dbo].[' + tbl + '] (\n'
             + '    [Id] INT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n'
             + colLines
             + ',\n    [ReceivedAt] DATETIME2 NOT NULL DEFAULT GETUTCDATE()\n);\n\n';
    });
    showSqlPreview(ddl.trim());
}

function generateInsert() {
    var defaultTable = document.getElementById('db-table').value || 'JobMessages';
    var realFields   = fields.filter(function(f) { return !f.isGroup; });

    // Group by target table
    var tableMap = {};
    realFields.forEach(function(f) {
        var tbl = (f.dbTable && f.dbTable.trim()) ? f.dbTable.trim() : defaultTable;
        if (!tableMap[tbl]) tableMap[tbl] = [];
        tableMap[tbl].push(f);
    });

    var allSql = '';
    Object.keys(tableMap).forEach(function(tbl) {
        var cols = tableMap[tbl];
        var keyField = cols.length > 0 ? cols[0].name : 'Id';
        var colNames = cols.map(function(f) { return '[' + ((f.dbCol && f.dbCol.trim()) ? f.dbCol.trim() : f.name) + ']'; }).join(', ');
        var params   = cols.map(function(f) { return '@' + f.name; }).join(', ');
        var updateLines = cols
            .filter(function(f) { return f.name !== keyField; })
            .map(function(f) { return '    [' + ((f.dbCol && f.dbCol.trim()) ? f.dbCol.trim() : f.name) + '] = @' + f.name; })
            .join(',\n');
        allSql += '-- Target table: ' + tbl + '\n'
               + 'MERGE INTO [dbo].[' + tbl + '] AS target\n'
               + 'USING (VALUES (@' + keyField + ')) AS source (' + keyField + ')\n'
               + 'ON target.[' + keyField + '] = source.[' + keyField + ']\n'
               + 'WHEN MATCHED THEN\n'
               + '  UPDATE SET\n'
               + updateLines + (updateLines ? ',\n' : '')
               + '    [ReceivedAt] = GETUTCDATE()\n'
               + 'WHEN NOT MATCHED THEN\n'
               + '  INSERT (' + colNames + ', [ReceivedAt])\n'
               + '  VALUES (' + params + ', GETUTCDATE());\n\n';
    });
    showSqlPreview(allSql.trim());
}

function showSqlPreview(sql) {
    document.getElementById('sql-preview').textContent = sql;
    document.getElementById('sql-preview-wrap').style.display = '';
}

function copySql() {
    navigator.clipboard.writeText(document.getElementById('sql-preview').textContent);
    toast('SQL copied to clipboard', 'ok');
}

// ── Transform rules ───────────────────────────────────────────────────────
function addTransform() {
    var id = ++fieldIdCounter;
    transforms.push({ id: id });
    renderTransforms();
}

function removeTransform(id) {
    transforms = transforms.filter(function(t) { return t.id !== id; });
    renderTransforms();
}

function renderTransforms() {
    var list = document.getElementById('transform-list');
    if (transforms.length === 0) {
        list.innerHTML = '<div style="color:var(--muted);font-size:.79rem;padding:4px 0">No rules — click + Add Rule</div>';
        return;
    }
    var html = '';
    transforms.forEach(function(t) {
        html += '<div class="transform-row">'
              + '<input type="text" placeholder="Source field name" oninput="transformChanged(' + t.id + ',\'src\',this.value)"/>'
              + '<select onchange="transformChanged(' + t.id + ',\'op\',this.value)">'
              + '<option>UPPERCASE</option><option>LOWERCASE</option><option>TRIM</option>'
              + '<option>DATE_FORMAT</option><option>REGEX_REPLACE</option><option>DEFAULT_IF_EMPTY</option><option>MASK_LAST_4</option>'
              + '</select>'
              + '<input type="text" placeholder="Arg / target field or value" oninput="transformChanged(' + t.id + ',\'arg\',this.value)"/>'
              + '<button onclick="removeTransform(' + t.id + ')" style="border:none;background:none;cursor:pointer;color:var(--muted);font-size:1rem">&#x2715;</button>'
              + '</div>';
    });
    list.innerHTML = html;
}

function transformChanged(id, prop, val) {
    var t = transforms.find(function(x) { return x.id === id; });
    if (t) t[prop] = val;
}

// ── Mapping validation ────────────────────────────────────────────────────
// Returns array of field names that are required but have no dbCol set.
function getMissingMappings() {
    return fields
        .filter(function(f) { return !f.isGroup && f.required && !(f.dbCol && f.dbCol.trim()); })
        .map(function(f) { return f.name; });
}

// ── Send ──────────────────────────────────────────────────────────────────
async function sendMessage() {
    var host      = document.getElementById('mb-host').value.trim();
    var schema    = document.getElementById('mb-schema-name').value.trim() || 'custom';
    var transport = document.getElementById('mb-transport').value;
    var fmt       = document.getElementById('payload-fmt').value;
    var priority  = document.getElementById('send-priority').value;
    var jobId     = document.getElementById('send-job-id').value.trim() || ('JOB-' + Date.now());

    if (!host) { toast('Enter a host/URL in Connection Settings', 'err'); return; }
    var _tr = document.getElementById('mb-transport').value;
    if (/HTTP|JSON_API|API/i.test(_tr) && !/^https?:\/\/[^\s\/]+/i.test(host)) { toast('The URL must start with http:// or https://', 'err'); return; }
    var _probs = allFieldProblems();
    if (_probs.length) { toast('Fix the field problems first: ' + _probs[0], 'err'); return; }

    // MAP-VAL: enforce that required fields have column mappings before sending
    var missing = getMissingMappings();
    if (missing.length > 0) {
        toast('Mapping required: ' + missing.join(', '), 'err');
        logEntry('&#x274C; Mapping incomplete — required fields without DB column: ' + missing.join(', '), 'err');
        // Scroll to mapping review panel
        var panel = document.getElementById('mapping-review-section');
        if (panel) panel.scrollIntoView({ behavior: 'smooth', block: 'start' });
        return;
    }

    var realFields = fields.filter(function(f) { return !f.isGroup; });
    var defaultTable = document.getElementById('db-table').value || '';

    // Build the payload with field values AND the mapping metadata so the
    // receiving system (or backend relay) knows exactly which column/table each value targets.
    var fieldMappings = {};
    realFields.forEach(function(f) {
        fieldMappings[f.name] = {
            value:   f.sample || typePlaceholder(f.type),
            dbCol:   (f.dbCol && f.dbCol.trim())   ? f.dbCol.trim()   : f.name,
            dbTable: (f.dbTable && f.dbTable.trim()) ? f.dbTable.trim() : defaultTable
        };
    });

    var obj = {
        _meta: { jobId: jobId, schema: schema, priority: priority, sentAt: new Date().toISOString(), source: 'CareConnect' },
        _mapping: fieldMappings
    };
    // Also flatten field values at top level for backwards-compatible receivers
    realFields.forEach(function(f) { obj[f.name] = f.sample || typePlaceholder(f.type); });

    logEntry('Sending [' + transport + '] to ' + host + '...', 'info');

    try {
        var payload = fmt === 'json' ? JSON.stringify(obj, null, 2) : document.getElementById('payload-preview').textContent;
        var token   = (document.querySelector('[name="__RequestVerificationToken"]') || {}).value || '';

        if (transport === 'JSON_API' || transport === 'HTTP_GET') {
            var authType  = document.getElementById('mb-auth-type').value;
            var authToken = document.getElementById('mb-auth-token').value;
            var hdrs      = { 'Content-Type': 'application/json', 'X-Schema': schema, 'X-Job-Id': jobId };
            if (authType === 'bearer' && authToken) hdrs['Authorization'] = 'Bearer ' + authToken;
            if (authType === 'api_key' && authToken) hdrs['X-API-Key'] = authToken;

            var resp = await fetch('/api/messagerelay/send', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
                body: JSON.stringify({ destination: host, payload: payload, schema: schema, jobId: jobId, headers: hdrs, transport: transport })
            });
            // UAT-01: parse body to get real delivery status, not just relay server HTTP 200
            var r = await resp.json().catch(function() { return {}; });
            if (resp.ok && r.ok !== false) {
                logEntry('&#x2705; Sent OK — HTTP ' + (r.statusCode || 200) + ' — JobId: ' + jobId, 'ok');
                toast('Message sent successfully', 'ok');
            } else {
                var errDetail = (r && r.message) ? r.message : ('HTTP ' + resp.status);
                logEntry('&#x274C; Send failed — ' + errDetail + ' — JobId: ' + jobId, 'err');
                toast('Send failed — ' + errDetail, 'err');
            }
        } else {
            var portEl = document.getElementById('mb-port');
            var resp2  = await fetch('/api/messagerelay/send', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
                body: JSON.stringify({ destination: host, port: parseInt(portEl ? portEl.value : '0'), payload: payload, schema: schema, jobId: jobId, transport: transport })
            });
            // UAT-01: check actual delivery result from body
            var r2 = await resp2.json().catch(function() { return {}; });
            if (resp2.ok && r2.ok !== false) {
                logEntry('&#x2705; Sent via ' + transport + ' — JobId: ' + jobId, 'ok');
                toast('Message sent', 'ok');
            } else {
                var errDetail2 = (r2 && r2.message) ? r2.message : ('HTTP ' + resp2.status);
                logEntry('&#x274C; ' + transport + ' send failed — ' + errDetail2, 'err');
                toast('Send failed — ' + errDetail2, 'err');
            }
        }
    } catch (e) {
        logEntry('&#x274C; Error: ' + e.message, 'err');
        toast('Error: ' + e.message, 'err');
    }
}

function scheduleMessage() {
    toast('Scheduling is configured via Channel settings → Schedule tab', 'info');
}

// ── Connection test ───────────────────────────────────────────────────────
async function testConnection() {
    var el = document.getElementById('conn-status');
    el.textContent = 'Testing...'; el.style.color = 'var(--blue)';
    try {
        var host  = document.getElementById('mb-host').value.trim();
        var token = (document.querySelector('[name="__RequestVerificationToken"]') || {}).value || '';
        var resp  = await fetch('/api/messagerelay/ping', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
            body: JSON.stringify({ host: host, transport: document.getElementById('mb-transport').value })
        });
        // UAT-01: check body.ok (actual reachability), not resp.ok (just means our server responded)
        if (resp.ok) {
            var r = await resp.json().catch(function() { return { ok: false, message: 'No response body' }; });
            if (r.ok) { el.innerHTML = '&#x1F7E2; Connected — ' + (r.message || ''); el.style.color = '#1a8754'; }
            else       { el.innerHTML = '&#x1F534; Unreachable — ' + (r.message || 'connection failed'); el.style.color = '#c0392b'; }
        } else { el.innerHTML = '&#x1F534; Failed (' + resp.status + ')'; el.style.color = '#c0392b'; }
    } catch (e) {
        el.innerHTML = '&#x1F534; Unreachable'; el.style.color = '#c0392b';
    }
}

async function testDbConn() {
    var el = document.getElementById('db-status');
    el.textContent = 'Testing...'; el.style.color = 'var(--blue)';
    setTimeout(function() {
        el.innerHTML = '&#x26AA; DB test requires backend configuration';
        el.style.color = 'var(--muted)';
    }, 1000);
}

// ── Save / Load ───────────────────────────────────────────────────────────
function saveSchema() {
    var name = (document.getElementById('mb-schema-name').value || '').trim();
    if (!name) { toast('Enter a schema name before saving', 'err'); return; }
    var _sp = allFieldProblems();
    if (_sp.length) { toast('Fix the field problems first: ' + _sp[0], 'err'); return; }

    // MAP-SAVE-WARN: warn about unmapped required fields but don't block save
    var missing = getMissingMappings();
    if (missing.length > 0) {
        toast('Saved with unmapped required fields: ' + missing.join(', '), 'info');
    }

    var schema = {
        name:      name,
        desc:      document.getElementById('mb-desc').value,
        transport: document.getElementById('mb-transport').value,
        host:      document.getElementById('mb-host').value,
        dbTable:   document.getElementById('db-table').value,
        dbEngine:  document.getElementById('db-engine').value,
        fields:    fields,          // includes dbCol + dbTable per field
        transforms: transforms
    };
    // Save to localStorage (client-side cache)
    var key = 'cc_msgbuilder_' + name;
    try { localStorage.setItem(key, JSON.stringify(schema)); } catch(e) {}

    // BUG-FIX-SCHEMA-AUDIT: Also POST to server so the save is audited in the
    // audit log (uses the existing /MessageBuilder/Save endpoint).
    var tok = document.querySelector('input[name="__RequestVerificationToken"]');
    var headers = { 'Content-Type': 'application/json' };
    if (tok) headers['RequestVerificationToken'] = tok.value;
    var payload = {
        name:        name,
        messageType: schema.transport || 'Custom',
        delimiter:   '|',
        description: schema.desc || '',
        definition:  JSON.stringify(schema)   // full schema with per-field mapping
    };
    fetch('/MessageBuilder/Save', {
        method: 'POST',
        headers: headers,
        body: JSON.stringify(payload)
    })
    .then(function(r){ return r.json(); })
    .then(function(d){ toast(d.ok ? 'Schema saved: ' + name : ('Save failed: ' + (d.error || 'Unknown error')), d.ok ? 'ok' : 'err'); })
    .catch(function(){ toast('Schema saved locally (server unavailable)', 'ok'); });
}

function loadSchemaModal() {
    var keys = [];
    try { keys = Object.keys(localStorage).filter(function(k) { return k.startsWith('cc_msgbuilder_'); }); } catch(e) {}
    if (keys.length === 0) { toast('No saved schemas found', 'info'); return; }
    var chosen = prompt('Saved schemas:\n' + keys.map(function(k) { return k.replace('cc_msgbuilder_', ''); }).join('\n') + '\n\nEnter name to load:');
    if (!chosen) return;
    var data = null;
    try { data = localStorage.getItem('cc_msgbuilder_' + chosen); } catch(e) {}
    if (!data) { toast('Schema not found', 'err'); return; }
    try {
        var s = JSON.parse(data);
        document.getElementById('mb-schema-name').value = s.name    || '';
        document.getElementById('mb-desc').value        = s.desc    || '';
        document.getElementById('mb-transport').value   = s.transport || 'JSON_API';
        document.getElementById('mb-host').value        = s.host    || '';
        document.getElementById('db-table').value       = s.dbTable || '';
        document.getElementById('db-engine').value      = s.dbEngine || 'SQL Server';
        fields     = (s.fields || []).map(function(f) {
            // Backfill dbTable for schemas saved before this feature
            if (typeof f.dbTable === 'undefined') f.dbTable = '';
            return f;
        });
        transforms = s.transforms || [];
        var ids = fields.map(function(f) { return f.id || 0; })
                 .concat(transforms.map(function(t) { return t.id || 0; }));
        if (ids.length) fieldIdCounter = Math.max.apply(null, [fieldIdCounter].concat(ids));
        renderFields(); renderTransforms(); refreshPayload(); renderMappingReview();
        toast('Loaded: ' + chosen, 'ok');
    } catch (e) { toast('Failed to load schema', 'err'); }
}

function exportSchema() {
    var schema = {
        name:      document.getElementById('mb-schema-name').value,
        transport: document.getElementById('mb-transport').value,
        host:      document.getElementById('mb-host').value,
        dbTable:   document.getElementById('db-table').value,
        fields:    fields,          // includes per-field dbTable
        transforms:transforms
    };
    var blob = new Blob([JSON.stringify(schema, null, 2)], { type: 'application/json' });
    var a    = document.createElement('a');
    a.href   = URL.createObjectURL(blob);
    a.download = (schema.name || 'schema') + '.json';
    a.click();
    toast('Schema exported', 'ok');
}

// ── Log ───────────────────────────────────────────────────────────────────
function logEntry(msg, type) {
    var log = document.getElementById('send-log');
    var ts  = new Date().toLocaleTimeString();
    var cls = type === 'ok' ? 'log-ok' : type === 'err' ? 'log-err' : '';
    var itl = log.querySelector('i');
    if (itl) log.innerHTML = '';
    var div = document.createElement('div');
    div.className = 'log-entry ' + cls;
    div.innerHTML = '<span class="log-ts">' + ts + '</span>' + msg;
    log.insertBefore(div, log.firstChild);
}

function clearLog() {
    document.getElementById('send-log').innerHTML = '<div style="color:var(--muted);font-style:italic">Log cleared.</div>';
}

// ── Toast ─────────────────────────────────────────────────────────────────
function toast(msg, type) {
    var t = document.getElementById('mb-toast');
    t.textContent = msg;
    t.style.background = type === 'ok' ? '#1a8754' : type === 'err' ? '#c0392b' : '#2C71DE';
    t.style.display = 'block';
    setTimeout(function() { t.style.display = 'none'; }, 3200);
}

// ── Util ──────────────────────────────────────────────────────────────────
function esc(s) {
    return String(s || '')
        .replace(/&/g, '&amp;')
        .replace(/</g, '&lt;')
        .replace(/>/g, '&gt;')
        .replace(/"/g, '&quot;');
}

function copyPayload() {
    navigator.clipboard.writeText(document.getElementById('payload-preview').textContent);
    toast('Payload copied', 'ok');
}


// ── Import fields from a sample JSON model (pasted, or fetched from a client's GET/POST API) ──────────
function _mbInferType(v) {
    if (typeof v === 'boolean') return 'boolean';
    if (typeof v === 'number') return Number.isInteger(v) ? 'number' : 'decimal';
    if (typeof v === 'string') {
        if (/^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}/.test(v)) return 'datetime';
        if (/^\d{4}-\d{2}-\d{2}$/.test(v)) return 'date';
    }
    return 'string';
}
function _mbFlatten(obj, prefix, out) {
    Object.keys(obj).forEach(function (k) {
        var v = obj[k], name = prefix ? prefix + '.' + k : k;
        if (v !== null && typeof v === 'object' && !Array.isArray(v)) _mbFlatten(v, name, out);
        else if (Array.isArray(v)) {
            if (v.length && v[0] !== null && typeof v[0] === 'object') _mbFlatten(v[0], name + '[0]', out);
            else out.push({ name: name, type: 'string', sample: v.join(',') });
        } else out.push({ name: name, type: _mbInferType(v), sample: v === null ? '' : String(v) });
    });
    return out;
}
function importModelFromJson(text) {
    var data;
    window._mbImportErr = '';
    try { data = JSON.parse(text); } catch (e) { window._mbImportErr = 'That is not valid JSON: ' + e.message; toast(window._mbImportErr, 'err'); return false; }
    if (Array.isArray(data) && data.length === 0) { window._mbImportErr = 'The API returned an empty list, so there is no record to build fields from.'; toast(window._mbImportErr, 'err'); return false; }
    // an API often wraps the record in an array or a {data:[...]} envelope: use the first record
    if (Array.isArray(data)) data = data[0];
    if (data && !Array.isArray(data) && typeof data === 'object') {
        var keys = Object.keys(data);
        if (keys.length === 1 && Array.isArray(data[keys[0]]) && data[keys[0]][0] && typeof data[keys[0]][0] === 'object') data = data[keys[0]][0];
    }
    if (!data || typeof data !== 'object') { window._mbImportErr = 'No fields found in that JSON.'; toast(window._mbImportErr, 'err'); return false; }
    var list = _mbFlatten(data, '', []);
    if (!list.length) { window._mbImportErr = 'No fields found in that JSON.'; toast(window._mbImportErr, 'err'); return false; }
    fields = [];
    list.forEach(function (f) { addFieldData(f.name, f.type, f.sample, f.name.replace(/[^A-Za-z0-9_]/g, '_'), '', false); });
    renderFields(); refreshPayload(); renderMappingReview();
    toast('Imported ' + list.length + ' fields from the sample', 'ok');
    return true;
}
function toggleDraftPanel() {
    var p = document.getElementById('mb-draft-panel');
    if (p) p.style.display = (p.style.display === 'none' || !p.style.display) ? 'block' : 'none';
}
async function draftFromSample() {
    var st = document.getElementById('mb-draft-status'), nt = document.getElementById('mb-draft-notes');
    var sample = document.getElementById('mb-draft-sample').value;
    nt.textContent = '';
    if (!sample.trim()) { st.style.color = '#c0392b'; st.textContent = 'Paste a sample first.'; return; }
    if (fields.length && !confirm('Replace the ' + fields.length + ' field(s) already in the builder with the drafted ones?')) return;
    st.style.color = 'var(--blue)'; st.textContent = 'Drafting...';
    var token = (document.querySelector('[name="__RequestVerificationToken"]') || {}).value || '';
    try {
        var resp = await fetch('/MessageBuilder/DraftFromSample', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
            body: JSON.stringify({ sample: sample, delimiter: (document.getElementById('mb-draft-delim') || {}).value || '', hasHeader: !!(document.getElementById('mb-draft-hdr') || { checked: true }).checked })
        });
        if (!resp.ok) { st.style.color = '#c0392b'; st.textContent = resp.status === 400 ? 'The request was rejected. Reload the page and try again.' : 'Could not draft (HTTP ' + resp.status + ').'; return; }
        var r = await resp.json();
        if (!r.ok) { st.style.color = '#c0392b'; st.textContent = r.message || 'Could not draft.'; return; }
        fields = [];
        r.fields.forEach(function (f) { addFieldData(f.name, f.type, f.sample, f.dbCol, '', f.required); });
        renderFields(); refreshPayload(); renderMappingReview();
        st.style.color = '#1a8754'; st.textContent = 'Drafted ' + r.fields.length + ' fields from the ' + r.format.toUpperCase() + ' sample. Please review them.';
        nt.textContent = (r.notes || []).join(' ');
    } catch (e) { st.style.color = '#c0392b'; st.textContent = 'Request failed.'; }
}
function toggleImportPanel() {
    var p = document.getElementById('mb-import-panel');
    if (p) p.style.display = (p.style.display === 'none' || !p.style.display) ? 'block' : 'none';
}
async function importFromApi() {
    var url = document.getElementById('mb-imp-url').value.trim();
    var st = document.getElementById('mb-imp-status');
    if (!url) { st.textContent = 'Enter the API URL.'; return; }
    st.style.color = 'var(--blue)'; st.textContent = 'Fetching...';
    var token = (document.querySelector('[name="__RequestVerificationToken"]') || {}).value || '';
    try {
        var resp = await fetch('/api/messagerelay/fetch-model', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
            body: JSON.stringify({ url: url, method: document.getElementById('mb-imp-method').value,
                body: document.getElementById('mb-imp-body').value, authHeader: document.getElementById('mb-imp-auth').value })
        });
        var r = await resp.json();
        if (!r.ok) { st.style.color = '#c0392b'; st.textContent = r.message || 'Failed'; return; }
        if (importModelFromJson(r.body)) { st.style.color = '#1a8754'; st.textContent = 'Fields created from the API response.'; }
        else { st.style.color = '#c0392b'; st.textContent = window._mbImportErr || 'The response was not usable JSON.'; }
    } catch (e) { st.style.color = '#c0392b'; st.textContent = 'Request failed.'; }
}
function importFromPasted() {
    var t = document.getElementById('mb-imp-json').value.trim();
    if (!t) { toast('Paste a sample JSON first.', 'err'); return; }
    importModelFromJson(t);
}


// ── Scheduled job: save the builder's fields + source + database + schedule as a job ──────────────
var _jobId = 0;
function _jv(id) { var e = document.getElementById(id); return e ? e.value.trim() : ''; }
function _jc(id) { var e = document.getElementById(id); return !!(e && e.checked); }
function _jset(id, v) { var e = document.getElementById(id); if (e) e.value = (v === null || v === undefined) ? '' : v; }
function _jstatus(msg, ok) { var e = document.getElementById('jb-status'); e.style.color = ok === true ? '#1a8754' : ok === false ? '#c0392b' : 'var(--blue)'; e.textContent = msg; }

function openJobPanel() {
    if (!_jobId) {
        if (!_jv('jb-table')) _jset('jb-table', document.getElementById('db-table').value);
        if (!_jv('jb-name')) _jset('jb-name', (document.getElementById('mb-schema-name') || {}).value || '');
    }
    jobSrcChanged(); jobFmtChanged(); jobSchedChanged(); jobIntegChanged();
    document.getElementById('job-modal').style.display = 'block';
}
function closeJobPanel() { document.getElementById('job-modal').style.display = 'none'; }
function jobSrcChanged() {
    var t = _jv('jb-src'), isF = t === 'Folder';
    document.getElementById('jb-loc-lbl').textContent = isF ? 'Folder path' : 'API URL';
    document.getElementById('jb-loc').placeholder = isF ? 'C:\\ClientData\\inbound' : 'https://client-api.example.com/patients';
    document.querySelectorAll('.jb-folder').forEach(function (e) { e.style.display = isF ? '' : 'none'; });
    document.querySelectorAll('.jb-api').forEach(function (e) { e.style.display = isF ? 'none' : ''; });
    document.querySelectorAll('.jb-post').forEach(function (e) { e.style.display = t === 'HttpPost' ? '' : 'none'; });
}
function jobFmtChanged() {
    var f = _jv('jb-fmt');
    document.querySelectorAll('.jb-delim').forEach(function (e) { e.style.display = f === 'Json' ? 'none' : ''; });
    var d = document.getElementById('jb-delim'); if (d) d.style.display = f === 'Delimited' ? '' : 'none';
    var dl = d && d.parentElement; if (dl) dl.style.display = f === 'Delimited' ? '' : 'none';
    var pat = document.getElementById('jb-pat');
    if (pat && /^\*\.(json|csv|txt)$/i.test(pat.value)) pat.value = f === 'Json' ? '*.json' : f === 'Csv' ? '*.csv' : '*.txt';
}
function jobIntegChanged() {
    var on = _jc('jb-integ');
    document.querySelectorAll('.jb-sqllogin').forEach(function (e) { e.style.display = on ? 'none' : ''; });
}
function jobSchedChanged() {
    var t = _jv('jb-sched');
    document.getElementById('jb-day').style.display = t === 'Weekly' ? '' : 'none';
    document.getElementById('jb-time-wrap').style.display = t === 'Interval' ? 'none' : '';
    document.getElementById('jb-int-wrap').style.display = t === 'Interval' ? '' : 'none';
}
function _jobDto() {
    return {
        id: _jobId, name: _jv('jb-name'), description: _jv('jb-desc'),
        fields: fields.map(function (f) { return { name: f.name, type: f.type, dbCol: f.dbCol, required: !!f.required }; }),
        sourceType: _jv('jb-src'), sourceLocation: _jv('jb-loc'), filePattern: _jv('jb-pat'), fileFormat: _jv('jb-fmt'),
        delimiter: _jv('jb-fmt') === 'Delimited' ? (document.getElementById('jb-delim').value || '|') : (_jv('jb-fmt') === 'Csv' ? ',' : '|'),
        hasHeader: _jc('jb-hdr'), sourceAuthHeader: document.getElementById('jb-auth').value, sourcePostBody: _jv('jb-body'),
        dbServer: _jv('jb-dbserver'), dbPort: _jv('jb-dbport') ? parseInt(_jv('jb-dbport'), 10) : null, dbName: _jv('jb-dbname'),
        dbUser: _jv('jb-dbuser'), dbIntegrated: _jc('jb-integ'), dbPassword: document.getElementById('jb-dbpw').value, dbTrustCert: _jc('jb-trust'),
        targetTable: _jv('jb-table'), keyColumn: _jv('jb-key'), autoCreateTable: _jc('jb-create'),
        scheduleType: _jv('jb-sched'), scheduleTime: _jv('jb-time') || '02:00', scheduleDay: parseInt(_jv('jb-day') || '1', 10),
        intervalMinutes: parseInt(_jv('jb-int') || '60', 10), isEnabled: _jc('jb-on')
    };
}
async function _jobPost(url, dto) {
    var token = (document.querySelector('[name="__RequestVerificationToken"]') || {}).value || '';
    var resp = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token }, body: JSON.stringify(dto) });
    if (!resp.ok) throw new Error('HTTP ' + resp.status);
    return resp.json();
}
function _jmark(id, msg) { var e = document.getElementById(id); if (!e) return; if (msg) { e.classList.add('fld-bad'); e.title = msg; } else { e.classList.remove('fld-bad'); e.title = ''; } }
function jobValidate(forSave) {
    var errs = [];
    ['jb-name','jb-loc','jb-dbserver','jb-dbname','jb-dbuser','jb-dbpw','jb-table','jb-key','jb-dbport','jb-time','jb-int'].forEach(function (i) { _jmark(i, ''); });
    function need(id, msg) { if (!_jv(id) && !(id === 'jb-dbpw')) { _jmark(id, msg); errs.push(msg); } }
    need('jb-name', 'Give the job a name');
    var src = _jv('jb-src'), loc = _jv('jb-loc');
    if (!loc) { _jmark('jb-loc', 'Required'); errs.push(src === 'Folder' ? 'Enter the folder path' : 'Enter the API URL'); }
    else if (src === 'Folder' && !/^([A-Za-z]:[\\\/]|\\\\|\/)/.test(loc)) { _jmark('jb-loc', 'Use a full path such as C:\\Data\\in'); errs.push('The folder must be a full path'); }
    else if (src !== 'Folder' && !/^https?:\/\/[^\s\/]+/i.test(loc)) { _jmark('jb-loc', 'Must start with http:// or https://'); errs.push('The API URL must start with http:// or https://'); }
    need('jb-dbserver', 'Enter the database server'); need('jb-dbname', 'Enter the database name');
    var integ = _jc('jb-integ');
    if (!integ) { need('jb-dbuser', 'Enter the database user'); if (forSave && !_jobId && !document.getElementById('jb-dbpw').value) { _jmark('jb-dbpw', 'Required'); errs.push('Enter the database password'); } }
    var port = _jv('jb-dbport'); if (port && (!/^\d+$/.test(port) || +port < 1 || +port > 65535)) { _jmark('jb-dbport', '1 to 65535'); errs.push('The port must be 1 to 65535'); }
    var tbl = _jv('jb-table');
    if (!tbl) { _jmark('jb-table', 'Required'); errs.push('Enter the target table'); }
    else if (!/^[A-Za-z_][A-Za-z0-9_ ]*(\.[A-Za-z_][A-Za-z0-9_ ]*)?$/.test(tbl)) { _jmark('jb-table', 'For example dbo.Patients'); errs.push('The table name is not valid'); }
    var key = _jv('jb-key');
    if (key && !fields.some(function (f) { return !f.isGroup && (f.dbCol || '').trim().toLowerCase() === key.toLowerCase(); })) { _jmark('jb-key', 'Must be one of the DB columns of your fields'); errs.push('The key column is not one of the mapped columns'); }
    if (_jv('jb-sched') === 'Interval') { var n = parseInt(_jv('jb-int') || '0', 10); if (!(n >= 5)) { _jmark('jb-int', 'At least 5'); errs.push('The interval must be at least 5 minutes'); } }
    else if (!_jv('jb-time')) { _jmark('jb-time', 'Required'); errs.push('Choose the run time'); }
    if (!fields.some(function (f) { return !f.isGroup && (f.dbCol || '').trim(); })) errs.push('Map at least one field to a DB column');
    allFieldProblems().forEach(function (p) { errs.push(p); });
    return errs;
}
async function jobSave() {
    var _e = jobValidate(true);
    if (_e.length) { _jstatus(_e.length + ' problem' + (_e.length > 1 ? 's' : '') + ': ' + _e.slice(0, 3).join('; '), false); return; }
    _jstatus('Saving...');
    try {
        var r = await _jobPost('/MessageJobs/Save', _jobDto());
        if (!r.ok) { _jstatus(r.error || 'Could not save the job.', false); return; }
        _jobId = r.id;
        _jstatus('Saved. ' + (r.nextRun ? 'Next run: ' + r.nextRun + ' (server time).' : 'The job is paused.') + ' You can manage it under Message Jobs.', true);
        toast('Job saved', 'ok');
    } catch (e) { _jstatus('Could not save the job: ' + e.message, false); }
}
async function jobTestDb() {
    var _e = jobValidate(false).filter(function (m) { return /database|server|user|port|table/i.test(m); });
    if (_e.length) { _jstatus(_e.join('; '), false); return; }
    _jstatus('Connecting...');
    try { var r = await _jobPost('/MessageJobs/TestDb', _jobDto()); _jstatus(r.message, r.ok); }
    catch (e) { _jstatus('Test failed: ' + e.message, false); }
}
async function jobPreview() {
    var _e = jobValidate(false).filter(function (m) { return /folder|URL|interval|run time/i.test(m); });
    if (_e.length) { _jstatus(_e.join('; '), false); return; }
    _jstatus('Reading the source...');
    var box = document.getElementById('jb-preview'); box.style.display = 'none';
    try {
        var r = await _jobPost('/MessageJobs/Preview', _jobDto());
        if (!r.ok) { _jstatus(r.error || 'Could not read the source.', false); return; }
        _jstatus(r.message, true);
        if (r.rows && r.rows.length) { box.textContent = JSON.stringify(r.rows, null, 1); box.style.display = 'block'; }
    } catch (e) { _jstatus('Preview failed: ' + e.message, false); }
}
async function loadJobFromUrl() {
    var m = /[?&]job=(\d+)/.exec(location.search);
    if (!m) return;
    try {
        var j = await (await fetch('/MessageJobs/Get?id=' + m[1])).json();
        _jobId = j.id;
        fields = [];
        (j.fields || []).forEach(function (f) { addFieldData(f.name, f.type || 'string', '', f.dbCol || '', '', !!f.required); });
        renderFields(); refreshPayload(); renderMappingReview();
        _jset('jb-name', j.name); _jset('jb-desc', j.description); _jset('jb-src', j.sourceType); _jset('jb-loc', j.sourceLocation);
        _jset('jb-pat', j.filePattern); _jset('jb-fmt', j.fileFormat); _jset('jb-delim', j.delimiter); document.getElementById('jb-hdr').checked = !!j.hasHeader;
        _jset('jb-body', j.sourcePostBody); _jset('jb-dbserver', j.dbServer); _jset('jb-dbport', j.dbPort); _jset('jb-dbname', j.dbName); _jset('jb-dbuser', j.dbUser);
        document.getElementById('jb-dbpw').placeholder = j.hasDbPassword ? 'saved: leave blank to keep it' : '';
        document.getElementById('jb-auth').placeholder = j.hasAuthHeader ? 'saved: leave blank to keep it' : 'optional';
        document.getElementById('jb-trust').checked = !!j.dbTrustCert; document.getElementById('jb-integ').checked = !!j.dbIntegrated;
        _jset('jb-table', j.targetTable); _jset('jb-key', j.keyColumn); document.getElementById('jb-create').checked = !!j.autoCreateTable;
        _jset('jb-sched', j.scheduleType); _jset('jb-time', j.scheduleTime); _jset('jb-day', j.scheduleDay); _jset('jb-int', j.intervalMinutes);
        document.getElementById('jb-on').checked = !!j.isEnabled;
        var sn = document.getElementById('mb-schema-name'); if (sn && !sn.value) sn.value = j.name;
        openJobPanel();
    } catch (e) { toast('Could not load that job.', 'err'); }
}
document.addEventListener('DOMContentLoaded', function () { loadJobFromUrl(); });
