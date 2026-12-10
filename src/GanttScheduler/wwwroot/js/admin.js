// 관리: 기준 정보를 단계별 열(컬럼 탐색) 형태로 조회·편집
(function () {
    'use strict';

    var esc = App.esc, icon = App.icon;
    var body = document.getElementById('admin-body');
    var isAdmin = body.dataset.admin === '1';
    // 종류별·단계별 이름 길이 상한 — 서버 검사·DB 열 길이와 같은 값(서버가 data-limits 로 준다)
    var limits = {};
    try { limits = JSON.parse(body.dataset.limits || '{}'); } catch (e) { limits = {}; }
    var fieldLimits = {};
    try { fieldLimits = JSON.parse(body.dataset.fieldLimits || '{}'); } catch (e) { fieldLimits = {}; }
    function maxLen(level) { var l = limits[kind]; return (l && l[level - 1]) || 50; }

    var CATEGORY_KINDS = { general: '일반', automation: '물류 자동화 (기기 내역 입력)', container: '용기 (용기 내역 입력)' };
    var STAGE_KINDS = { normal: '일반', inspection: '검수 (입고 추천일 기준)', inbound: '입고 (추천일 표시)' };

    // 종류별 화면 구성. removable: 사용 중지 대신 바로 삭제하는 단계(과제가 참조하지 않는다).
    // deletable: '사용 중지'와 '삭제'를 고를 수 있는 단계 — 과제·사용자가 쓰는 항목은 서버가 삭제를 거절한다(MasterService.DeleteAsync).
    // byName: 과제에 이름(글자)으로만 남아 쓰인 적이 있어도 지울 수 있다
    var KINDS = {
        location: { levels: ['법인', '제품군', '라인', '층'], deletable: [1, 2, 3, 4] },
        category: { levels: ['유형', '기본 단계', '체크 항목'], removable: [2, 3], deletable: [1] },
        equipment: { levels: ['대분류', '하위 타입'], deletable: [1, 2] },
        container: { levels: ['용기 종류'], deletable: [1] },
        vendor: { levels: ['협력사'], deletable: [1], byName: true },
        org: { levels: ['그룹', '파트'], deletable: [1, 2] },
        user: { levels: ['사용자'], fixedOrder: true },
        holiday: { levels: ['공휴일'], fixedOrder: true, removable: [1] },
        reason: { levels: ['지연 사유 분류'], deletable: [1] },
        purpose: { levels: ['과제 구분'], deletable: [1], byName: true },
        // 열 탐색이 아닌 탭 — admin-people.js 가 그린다
        changes: { custom: true },
        usage: { custom: true }
    };

    var kind = 'location';
    var nodes = [];
    var selected = {};      // level → 선택한 노드 id
    var holidayYear = null; // 공휴일 탭에서 보고 있는 연도
    var holidayNotice = null; // 마지막 공휴일 변경의 일정 영향 안내 (서버 문구)

    function url(handler) { return App.url('/Admin?handler=' + handler); }

    function conf() { return KINDS[kind]; }
    function removable(level) { return (conf().removable || []).indexOf(level) >= 0; }
    function deletable(level) { return (conf().deletable || []).indexOf(level) >= 0; }

    // 삭제할 수 없는 이유(화면이 아는 만큼 — 하위 항목·사용 수). 휴지통 과제·사용 중지 사용자는 서버가 마저 센다
    function deleteBlocked(n, level) {
        // 유형의 하위(기본 단계)는 함께 지워지므로 막지 않는다
        if (kind !== 'category') {
            var kids = nodes.filter(function (x) { return x.parentId === n.id && x.level === level + 1; }).length;
            if (kids) return '하위 항목 ' + kids + '개가 있어 삭제할 수 없음. 하위 항목을 먼저 삭제하거나, 사용 중지';
        }
        if (!conf().byName && n.uses) {
            return (kind === 'org' ? '사용자 ' + n.uses + '명이 이 소속이라' : kind === 'reason' ? '일정 변경 기록 ' + n.uses + '건이 이 분류를 쓰고 있어' : '과제 ' + n.uses + '건이 쓰고 있어') +
                ' 삭제할 수 없음. 사용 중지하면 기존 ' + (kind === 'org' ? '사용자' : kind === 'reason' ? '기록' : '과제') + '는 그대로 두고 새로 고를 때만 숨김';
        }
        return null;
    }

    function deleteMessage(n) {
        var name = '"' + n.name + '"';
        if (kind === 'category') return name + ' 유형을 삭제함. 딸린 기본 단계·기본 작업·템플릿 묶음도 함께 삭제됨. 되돌릴 수 없음';
        if (conf().byName && n.uses) return name + ' 항목을 삭제함. 기존 과제 ' + n.uses + '건에 적힌 이름은 그대로 남음. 되돌릴 수 없음';
        return name + ' 항목을 삭제함. 되돌릴 수 없음';
    }

    function childrenOf(level, parentId) {
        return nodes.filter(function (n) {
            if (kind === 'holiday') return +n.date.slice(0, 4) === holidayYear;   // 공휴일은 연도별로 본다
            return n.level === level && (level === 1 || n.parentId === parentId);
        });
    }

    // ── 공휴일: 연도 칩·여러 줄 붙여넣기 ──
    // 올해·내년은 항상 칩을 보인다. 공휴일이 하나도 없는 해는 근무일 계산이 주말만 빼고 세므로 노랑(위험)으로 알린다
    // (내년은 정부 발표가 나오는 10월부터 — 서버의 관리자 알림과 같은 기준)
    function holidayYears() {
        var y = +App.today.slice(0, 4), month = +App.today.slice(5, 7);
        var counts = {};
        counts[y] = 0;
        counts[y + 1] = 0;
        nodes.forEach(function (n) { var k = +n.date.slice(0, 4); counts[k] = (counts[k] || 0) + 1; });
        var years = Object.keys(counts).map(Number).sort(function (a, b) { return a - b; });
        function missing(k) { return counts[k] === 0 && (k === y || (k === y + 1 && month >= 10)); }
        return { years: years, counts: counts, thisYear: y, missing: missing };
    }

    function holidayBarHtml() {
        var h = holidayYears();
        if (holidayYear == null || h.years.indexOf(holidayYear) < 0) holidayYear = h.thisYear;
        var html = '<div class="year-bar"><div class="year-chips" role="group" aria-label="연도">';
        h.years.forEach(function (y) {
            html += '<button type="button" class="year-chip' + (h.missing(y) ? ' warn' : '') + '" data-year="' + y + '" aria-pressed="' + (y === holidayYear) + '">' +
                (h.missing(y) ? icon('alert') : '') + y + '년 <span class="num">' + h.counts[y] + '</span></button>';
        });
        html += '</div>';
        if (isAdmin) html += '<button type="button" class="btn small" data-paste>' + icon('plus') + '여러 날 붙여넣기</button>';
        html += '</div>';
        var gaps = h.years.filter(h.missing);
        if (gaps.length) {
            html += '<p class="form-warn" data-holiday-missing>' + icon('alert') + '<span>' + gaps.join('·') + '년 공휴일이 없음. 그 해 일정의 근무일 계산(일정 이동·지연 일수)이 주말만 빼고 셈' +
                (isAdmin ? ' 정부 발표(월력요항)를 \'여러 날 붙여넣기\'로 한 번에 넣을 수 있음' : '') + '</span></p>';
        }
        if (holidayNotice) html += '<p class="form-note" data-holiday-notice>' + icon('calendar') + '<span>' + esc(holidayNotice) + '</span></p>';
        return html;
    }

    function openPaste() {
        App.sheet({
            title: '공휴일 여러 날 붙여넣기',
            primary: '추가',
            html: field('text', '공휴일 목록', '<textarea name="text" rows="10" placeholder="2028-01-01\t신정&#10;2028-01-26\t설날"></textarea>') +
                '<span class="hint">한 줄에 날짜와 이름 하나씩. 날짜와 이름은 TAB(Excel·표에서 복사)이나 공백으로 나눔. ' +
                '2028-01-01 · 2028.1.1 · 2028년 1월 1일 모두 됨. 이미 있는 날짜는 건너뜀</span>',
            onSubmit: async function (form) {
                var before = holidayYears().counts;
                await change('PasteHolidays', { text: form.elements.text.value });
                // 새로 들어간 해 중 가장 이른 해를 보인다
                var after = holidayYears();
                var grown = after.years.filter(function (y) { return after.counts[y] > (before[y] || 0); });
                if (grown.length) { holidayYear = grown[0]; render(); }
            }
        });
    }

    // 사용 수(그 항목을 쓰는 과제 수 — 조직은 사용자 수, 지연 사유는 기록 수). 서버가 센 값
    function usesText(n) {
        if (n.uses == null) return '';
        return (kind === 'org' ? '사용자 ' : kind === 'reason' ? '기록 ' : '과제 ') + n.uses;
    }

    function extraText(n) {
        if (kind === 'location' && n.level === 1) return [n.shortName ? '약칭 ' + n.shortName : '', n.country, '해상 ' + (n.oceanLeadDays || 0) + '일', usesText(n)].filter(Boolean).join(' · ');
        if (kind === 'category' && n.level === 1) return [n.kind === 'automation' ? '기기 내역' : n.kind === 'container' ? '용기 내역' : '', usesText(n)].filter(Boolean).join(' · ');
        if (kind === 'category' && n.level === 2) {
            return [n.kind === 'inspection' ? '검수' : n.kind === 'inbound' ? '입고' : '', n.parallel ? '앞 단계와 동시' : '',
                n.defaultWorkDays != null ? '기본 ' + n.defaultWorkDays + '근무일' : ''].filter(Boolean).join(' · ');
        }
        if (kind === 'user') return [n.org, n.isAdmin ? '관리자' : '', AdminPeople.loadText(n),
            // 마지막 접속은 관리자에게만 온다 — 관리자가 아니면 '미접속'으로 잘못 보이지 않게 아예 쓰지 않는다
            isAdmin ? (n.lastSeen ? '최근 접속 ' + n.lastSeen : '미접속') : ''].filter(Boolean).join(' · ');
        if (kind === 'holiday') return n.date;
        return usesText(n);
    }

    // ── CSV 붙여넣기 (관리자, 열 탐색 탭 공통) ──
    // 서버가 줄마다 추가·이미 있음·문제를 판정한 미리보기를 보이고(Admin?handler=Paste, apply=false), 문제가 없을 때만 적용한다
    function csvRowHtml(r) {
        var label = r.action === 'add' ? '<span class="chip ok">추가</span>' : r.action === 'exists' ? '<span class="chip">이미 있음</span>' : '<span class="chip alarm">문제</span>';
        return '<tr class="' + (r.action === 'error' ? 'row-bad' : '') + '" data-line="' + r.line + '">' +
            '<td class="num" data-label="줄">' + r.line + '</td><td data-label="항목"><span class="preview-title">' + esc(r.text) + '</span></td>' +
            '<td data-label="결과">' + label + '</td></tr>' +
            (r.message ? '<tr class="row-bad-detail"><td colspan="3"><p class="' + (r.action === 'error' ? 'form-error' : 'form-note') + ' row-issue">' + icon(r.action === 'error' ? 'alert' : 'check') + '<span>' + esc(r.message) + '</span></p></td></tr>' : '');
    }

    function csvPreviewHtml(r) {
        var head = r.errors
            ? '<p class="form-error" data-csv-summary>' + icon('alert') + '<span>' + r.rows.length + '줄 중 ' + r.errors + '줄에 문제가 있음. 고친 뒤 다시 확인. 문제가 남아 있으면 아무것도 추가하지 않음</span></p>'
            : '<p class="form-note" data-csv-summary>' + icon('check') + '<span>' + r.added + '건을 추가함' + (r.skipped ? ' (이미 있는 ' + r.skipped + '건은 건너뜀)' : '') + '</span></p>';
        return head + '<div class="table-scroll"><table class="simple-table rows-table" data-csv-table><thead><tr><th class="num">줄</th><th>항목</th><th>결과</th></tr></thead><tbody>' +
            r.rows.map(csvRowHtml).join('') + '</tbody></table></div>';
    }

    function openCsv() {
        var k = kind;
        var preview = null, previewedText = null, timer = null, seq = 0, columns = null;
        var html = '<div class="field" data-field="text"><span class="label">CSV 붙여넣기</span>' +
            '<textarea name="text" rows="8" spellcheck="false" placeholder="첫 줄에 머리글을 두어도 됨. 샘플을 복사해 고쳐 사용" aria-describedby="csv-hint"></textarea>' +
            '<span class="hint" id="csv-hint" data-csv-hint>칸은 쉼표나 TAB 으로 나누고 한 줄에 하나씩. 이미 있는 이름은 건너뛰고 고치지 않음</span></div>' +
            '<div class="inline-btns"><button type="button" class="btn small" data-csv-check>' + icon('search') + '확인</button>' +
            '<button type="button" class="btn small" data-csv-sample>' + icon('copy') + '샘플 CSV 복사</button>' +
            '<a class="btn small" data-csv-download href="' + url('PasteSample') + '&kind=' + k + '&download=true" download>' + icon('download') + '샘플 CSV 파일</a></div>' +
            '<div data-csv-preview class="paste-preview"></div>';
        App.sheet({
            title: 'CSV 붙여넣기 · ' + (document.querySelector('#admin-tabs [data-kind="' + k + '"]') || {}).textContent,
            html: html,
            wide: true,
            primary: '추가',
            draftKey: 'admin.csv.' + k,
            onOpen: function (form, sheet) {
                var box = form.querySelector('[data-csv-preview]');
                var submit = sheet.el.querySelector('button[type=submit]');
                var hint = form.querySelector('[data-csv-hint]');
                // 칸 이름은 서버가 정한다(종류별) — 샘플 요청으로 함께 받아 안내에 쓴다
                App.get(url('PasteSample') + '&kind=' + k).then(function (r) {
                    columns = r.columns;
                    hint.textContent = '칸 순서: ' + r.columns.join(' · ') + '. 쉼표나 TAB 으로 나누고 한 줄에 하나씩. 이미 있는 이름은 건너뛰고 고치지 않음';
                }, function () { /* 안내만 없다 */ });
                function setSubmit() {
                    var n = preview && previewedText === form.elements.text.value && !preview.errors ? preview.added : 0;
                    submit.textContent = n ? n + '건 추가' : '추가';
                }
                async function check() {
                    var text = form.elements.text.value;
                    if (!text.trim()) { box.innerHTML = ''; preview = null; previewedText = null; setSubmit(); return; }
                    var my = ++seq;
                    box.setAttribute('aria-busy', 'true');
                    try {
                        var r = await App.post(url('Paste'), { kind: k, text: text, apply: false });
                        if (my !== seq) return;
                        preview = r.result;
                        previewedText = text;
                        box.innerHTML = csvPreviewHtml(preview);
                        sheet.setError(null);
                    } catch (err) {
                        if (my !== seq) return;
                        preview = null;
                        previewedText = null;
                        box.innerHTML = '';
                        sheet.setError(err.message, err.field);
                    } finally {
                        if (my === seq) box.removeAttribute('aria-busy');
                        setSubmit();
                    }
                }
                sheet.checkCsv = check;
                form.querySelector('[data-csv-check]').addEventListener('click', function (e) { App.busy(e.currentTarget, check); });
                form.querySelector('[data-csv-sample]').addEventListener('click', function (e) {
                    App.busy(e.currentTarget, async function () {
                        try {
                            var r = await App.get(url('PasteSample') + '&kind=' + k);
                            if (await App.copyText(r.text)) App.toast('샘플 CSV 복사 완료. 붙여넣기 칸이나 Excel 에 붙여 넣어 고쳐 사용');
                            else {
                                // 복사가 막힌 환경(http 등): 칸에 바로 넣어 보여 준다
                                form.elements.text.value = r.text;
                                form.elements.text.dispatchEvent(new Event('input', { bubbles: true }));
                                App.toast('클립보드를 쓸 수 없어 샘플을 입력칸에 넣음');
                            }
                        } catch (err) { sheet.setError(err.message, err.field); }
                    });
                });
                form.elements.text.addEventListener('input', function () {
                    clearTimeout(timer);
                    setSubmit();
                    timer = setTimeout(check, 500);
                });
                if (!App.isMobile()) form.elements.text.focus();
            },
            onClose: function () { clearTimeout(timer); },
            onSubmit: async function (form, sheet) {
                clearTimeout(timer);
                if (!preview || previewedText !== form.elements.text.value) { await sheet.checkCsv(); return false; }
                if (preview.errors) {
                    var bad = new Error('문제 있는 줄 ' + preview.errors + '개를 고친 뒤 다시 확인');
                    bad.field = 'text';
                    throw bad;
                }
                if (!preview.added) { App.toast('추가할 항목이 없음(모두 이미 있음)'); return; }
                var r = await App.post(url('Paste'), { kind: k, text: form.elements.text.value, apply: true });
                if (r.nodes) nodes = r.nodes;
                holidayNotice = k === 'holiday' ? (r.notice || null) : null;
                render();
                App.toast(r.notice || (r.result.added + '건 추가 완료'));
            }
        });
    }

    function render() {
        var c = conf();
        var html = kind === 'holiday' ? holidayBarHtml() : '';
        // 관리자: 종류별 CSV 일괄 입력 (공휴일 탭은 연도 띠에 '여러 날 붙여넣기'가 따로 있다)
        if (isAdmin && kind !== 'holiday') html += '<div class="admin-tools"><button type="button" class="btn small" data-csv>' + icon('upload') + 'CSV 붙여넣기</button>' +
            '<span class="hint">여러 항목을 한 번에 넣음. 샘플을 복사해 Excel 에서 채운 뒤 붙여 넣기</span></div>';
        html += '<div class="columns">';
        var parentId = null;
        for (var level = 1; level <= c.levels.length; level++) {
            var list = level === 1 || parentId != null ? childrenOf(level, parentId) : [];
            // 선택이 없거나 사라졌으면 첫 항목을 고른다
            if (!list.some(function (n) { return n.id === selected[level]; })) selected[level] = list.length ? list[0].id : null;
            var hasNext = level < c.levels.length;
            var canAdd = isAdmin && (level === 1 || parentId != null);

            html += '<div class="column"><div class="column-head"><span>' + c.levels[level - 1] + '</span><span class="count">' + list.length + '</span>' +
                // 제품군은 모든 법인 공통(서버가 같은 이름을 모든 법인에 맞춘다) — 추가·이름·순서·사용 중지·삭제가 모든 법인에 함께 적용
                (kind === 'location' && level === 2 ? '<span class="hint" data-common-groups title="추가·이름·순서·사용 중지·삭제가 모든 법인에 함께 적용">모든 법인 공통</span>' : '') +
                '</div><div class="column-list">';
            if (!list.length) {
                html += '<p class="column-empty">' + (level > 1 && parentId == null ? '상위 항목을 먼저 선택' : '등록된 항목이 없음') + '</p>';
            }
            list.forEach(function (n, i) {
                var extra = extraText(n);
                var sortable = isAdmin && !c.fixedOrder && list.length > 1;
                html += '<div class="node' + (hasNext && n.id === selected[level] ? ' sel' : '') + (n.active ? '' : ' off') + '"' + (sortable ? ' data-mv="' + level + ':' + n.id + '"' : '') + '>' +
                    (sortable ? App.dragGrip() : '') +
                    '<button type="button" class="node-main" data-select="' + level + ':' + n.id + '"' + (hasNext ? '' : ' data-edit="' + level + ':' + n.id + '"') + '>' +
                    '<span class="node-name">' + esc(n.name) + '</span>' +
                    (extra ? '<span class="node-extra">' + esc(extra) + '</span>' : '') +
                    (n.active ? '' : '<span class="chip">사용 중지</span>') + '</button>';
                if (isAdmin) {
                    html += '<span class="node-actions">';
                    html += '<button type="button" class="btn icon small" data-edit="' + level + ':' + n.id + '" aria-label="편집">' + icon('edit') + '</button></span>';
                }
                html += '</div>';
            });
            html += '</div>';
            if (canAdd) {
                html += '<form class="add-row" data-add="' + level + '">' +
                    (kind === 'holiday' ? '<input type="date" name="date" required aria-label="날짜" />' : '') +
                    '<input name="name" maxlength="' + maxLen(level) + '" required placeholder="' + c.levels[level - 1] + ' 이름" aria-label="' + c.levels[level - 1] + ' 이름" />' +
                    '<button type="submit" class="btn">' + icon('plus') + '<span class="hide-sm">추가</span></button></form>';
            }
            html += '</div>';
            parentId = selected[level];
            // 유형·단계: 기본 단계 열 바로 옆에 그 단계의 기본 작업 열(체크 항목과 나란히 — 둘 다 단계에 딸린 목록)
            if (kind === 'category' && level === 2) html += templateWorksHtml(selected[2]);
        }
        html += '</div>';
        if (kind === 'category') html += '<section class="column tw-panel" data-template-sets></section>';
        body.innerHTML = html;
        // 템플릿 묶음: 고른 유형의 묶음 목록(따로 받는다 — admin-templates.js)
        if (kind === 'category' && selected[1]) AdminTemplates.render(body.querySelector('[data-template-sets]'), find(1, selected[1]), isAdmin, url);
    }

    // ── 유형 > 단계 아래의 기본 작업 (서버 노드 level 4) ──
    // 체크 항목 열과 따로 그린다: 체크 항목의 하위가 아니라 단계의 또 다른 목록이기 때문이다
    function templateWorksOf(stageId) {
        return nodes.filter(function (n) { return n.level === 4 && n.parentId === stageId; });
    }

    function templateWorkExtra(n) {
        var pred = n.predecessorId ? find(4, n.predecessorId) : null;
        return ['시작 +' + (n.offsetWorkDays || 0) + '근무일', '기간 ' + (n.durationWorkDays || 1) + '근무일', pred ? '선행: ' + pred.name : '']
            .filter(Boolean).join(' · ');
    }

    function templateWorksHtml(stageId) {
        var stage = stageId ? find(2, stageId) : null;
        var list = stage ? templateWorksOf(stage.id) : [];
        var html = '<div class="column" data-template-works><div class="column-head"><span>기본 작업</span><span class="count">' + list.length + '</span></div><div class="column-list">';
        if (!stage) html += '<p class="column-empty">기본 단계를 먼저 선택</p>';
        else if (!list.length) html += '<p class="column-empty">등록된 기본 작업이 없음</p>';
        list.forEach(function (n, i) {
            var sortable = isAdmin && list.length > 1;
            html += '<div class="node"' + (sortable ? ' data-mv="4:' + n.id + '"' : '') + '>' + (sortable ? App.dragGrip() : '') +
                '<button type="button" class="node-main" data-tw-edit="' + n.id + '"><span class="node-name">' + esc(n.name) + '</span>' +
                '<span class="node-extra">' + esc(templateWorkExtra(n)) + '</span></button>';
            if (isAdmin) {
                html += '<span class="node-actions">' +
                    '<button type="button" class="btn icon small" data-tw-edit="' + n.id + '" aria-label="편집">' + icon('edit') + '</button></span>';
            }
            html += '</div>';
        });
        html += '</div>';
        // 이름만 적어 바로 추가: 앞 작업이 끝난 다음 근무일에 시작, 기간은 단계 기본 기간(없으면 5근무일). 자세한 값은 눌러서 고친다
        if (isAdmin && stage) {
            html += '<form class="add-row" data-tw-quick="' + stage.id + '">' +
                '<input name="name" maxlength="' + maxLen(4) + '" required placeholder="기본 작업 이름" aria-label="기본 작업 이름" />' +
                '<button type="submit" class="btn">' + icon('plus') + '<span class="hide-sm">추가</span></button></form>';
        }
        return html + '</div>';
    }

    function openTemplateWork(stageId, id) {
        var n = id ? find(4, id) : null;
        var parentId = n ? n.parentId : stageId;
        var stage = find(2, parentId);
        var others = templateWorksOf(parentId).filter(function (x) { return !n || x.id !== n.id; });
        var dis = isAdmin ? '' : ' disabled';
        var html = field('name', '작업명', '<input name="name" maxlength="' + maxLen(4) + '" required value="' + esc(n ? n.name : '') + '"' + dis + ' />') +
            '<div class="field-row">' +
            field('offsetWorkDays', '시작 (단계 시작부터, 근무일)', '<input name="offsetWorkDays" type="number" min="0" max="999" step="1" inputmode="numeric" required value="' + (n ? n.offsetWorkDays : 0) + '"' + dis + ' />') +
            field('durationWorkDays', '기간 (근무일)', '<input name="durationWorkDays" type="number" min="1" max="999" step="1" inputmode="numeric" required value="' + (n ? n.durationWorkDays : 5) + '"' + dis + ' />') +
            '</div>' +
            field('predecessorId', '선행 작업 <span class="opt">선택</span>', '<select name="predecessorId"' + dis + '><option value="">없음</option>' +
                others.map(function (x) { return '<option value="' + x.id + '"' + (n && n.predecessorId === x.id ? ' selected' : '') + '>' + esc(x.name) + '</option>'; }).join('') +
                '</select>') +
            '<span class="hint">선행을 고르면 과제에서 \'끝나면 시작\' 연결이 됨. 선행이 끝나기 전에 시작하도록 적혀 있으면 등록할 때 선행 뒤로 밀어 만듦</span>';
        App.sheet({
            title: (n ? '기본 작업 · ' + n.name : '기본 작업 추가') + (stage ? ' (' + stage.name + ')' : ''),
            html: html,
            primary: isAdmin ? (n ? '저장' : '추가') : null,
            danger: !isAdmin || !n ? null : {
                label: '삭제',
                onClick: async function (sheet) {
                    var ok = await App.confirm({ title: '삭제', message: '"' + n.name + '" 기본 작업을 삭제함. 이미 등록한 과제의 작업은 그대로 남음', verb: '삭제' });
                    if (!ok) return;
                    try {
                        await change('Toggle', { kind: kind, level: 4, id: n.id, dir: 0, active: null });
                        sheet.close();
                        App.toast('삭제 완료');
                    } catch (err) { sheet.setError(err.message, err.field); }
                }
            },
            onSubmit: async function (form) {
                var f = form.elements;
                ['offsetWorkDays', 'durationWorkDays'].forEach(function (k) {
                    if (!/^\d+$/.test(f[k].value.trim())) {
                        var bad = new Error('근무일은 0 이상의 정수로 입력');
                        bad.field = k;
                        throw bad;
                    }
                });
                await change('Save', {
                    kind: kind, level: 4, id: n ? n.id : null, parentId: parentId, name: f.name.value,
                    offsetWorkDays: +f.offsetWorkDays.value, durationWorkDays: +f.durationWorkDays.value,
                    predecessorId: f.predecessorId.value ? +f.predecessorId.value : null
                });
                App.toast(n ? '저장 완료' : '기본 작업 추가 완료');
            }
        });
    }

    async function load() {
        if (conf().custom) {
            if (kind === 'changes') AdminPeople.renderChanges(body);
            else AdminPeople.renderUsage(body, isAdmin);
            return;
        }
        body.innerHTML = '<div class="loading"><span class="spinner"></span>불러오는 중…</div>';
        try {
            var r = await App.get(url('Data') + '&kind=' + kind);
            nodes = r.nodes;
            render();
        } catch (err) {
            body.innerHTML = '<div class="card"><p class="form-error">' + icon('alert') + '<span>' + esc(err.message) + '</span></p>' +
                '<div class="form-actions"><button type="button" class="btn" id="retry">다시 시도</button></div></div>';
            document.getElementById('retry').addEventListener('click', load);
        }
    }

    // 변경 → 최신 목록. 서버 안내(notice — 공휴일이 걸린 진행 과제 등)가 있으면 알리고 공휴일 탭에는 남겨 둔다
    async function change(handler, payload) {
        var r = await App.post(url(handler), payload);
        nodes = r.nodes;
        holidayNotice = kind === 'holiday' ? (r.notice || null) : null;
        render();
        if (r.notice) App.toast(r.notice);
        return r;
    }

    function find(level, id) {
        return nodes.filter(function (n) { return n.level === level && n.id === id; })[0];
    }

    // 사용자에 연결된 접속 IP 목록. 지금 이 기기의 IP 는 해제할 수 없다(스스로 잠기지 않게)
    function ipItems(n) {
        // 관리자가 아니면 서버가 접속 날짜(addresses)를 주지 않는다 — IP 만 보인다
        var list = n.addresses || (n.ips || []).map(function (ip) { return { ip: ip }; });
        if (!list.length) return '<li class="muted">접속 이력 없음</li>';
        return list.map(function (a) {
            return '<li><span class="ip">' + esc(a.ip) + '</span>' +
                (a.lastSeen ? '<span class="hint">마지막 접속 ' + esc(a.lastSeen) + (a.current ? ' · 지금 이 기기' : '') + '</span>' : '') +
                (isAdmin && !a.current ? '<button type="button" class="btn icon small ghost" data-remove-ip="' + esc(a.ip) + '" aria-label="' + esc(a.ip) + ' 연결 해제" title="연결 해제">' + icon('x') + '</button>' : '') +
                '</li>';
        }).join('');
    }

    function field(name, label, inner) {
        return '<label class="field" data-field="' + name + '"><span class="label">' + label + '</span>' + inner + '</label>';
    }

    function options(map, value) {
        return Object.keys(map).map(function (k) {
            return '<option value="' + k + '"' + (k === value ? ' selected' : '') + '>' + map[k] + '</option>';
        }).join('');
    }

    async function openEdit(level, id) {
        var n = find(level, id);
        if (!n) return;
        // 사용자 편집에는 소속(그룹 → 파트) 목록이 필요하다
        var orgs = [];
        if (kind === 'user') {
            try { orgs = (await App.get(url('Data') + '&kind=org')).nodes.filter(function (o) { return o.active || o.id === n.orgUnitId; }); }
            catch (err) { App.toast(err.message, 'error'); return; }
        }
        var c = conf();
        var html = field('name', '이름', '<input name="name" maxlength="' + maxLen(level) + '" required value="' + esc(n.name) + '"' + (isAdmin ? '' : ' disabled') + ' />');
        if (kind === 'location' && level === 1) {
            html += field('country', '국가', '<input name="country" maxlength="' + (fieldLimits.country || '') + '" value="' + esc(n.country || '') + '" />') +
                field('shortName', '약칭 <span class="opt">선택</span>', '<input name="shortName" maxlength="' + maxLen(1) + '" value="' + esc(n.shortName || '') + '" placeholder="예: 본사" />') +
                '<span class="hint">과제명 규칙의 {법인} 자리에 이름 대신 씀. 비우면 이름을 씀</span>' +
                field('oceanLeadDays', '해상 운송 소요일', '<input name="oceanLeadDays" type="number" min="0" max="365" inputmode="numeric" value="' + (n.oceanLeadDays || 0) + '" />') +
                '<span class="hint">입고 단계의 추천일(검수일 + 소요일) 계산에 사용함. 국내는 0</span>';
        }
        if (kind === 'category' && level === 1) {
            html += field('subKind', '내역 입력', '<select name="subKind">' + options(CATEGORY_KINDS, n.kind) + '</select>') +
                AdminTemplates.titleRuleHtml(n, isAdmin);
        }
        if (kind === 'category' && level === 2) {
            html += field('subKind', '단계 성격', '<select name="subKind">' + options(STAGE_KINDS, n.kind) + '</select>') +
                field('defaultWorkDays', '기본 기간(근무일) <span class="opt">선택</span>',
                    '<input name="defaultWorkDays" type="number" min="0" max="999" step="1" inputmode="numeric" value="' + (n.defaultWorkDays != null ? n.defaultWorkDays : '') + '"' +
                    (isAdmin ? '' : ' disabled') + ' />') +
                '<span class="hint">앞 단계 목표일(첫 단계는 착수일)부터 이 단계 목표일까지의 근무일. 과제 등록 화면의 목표일 초안에 씀. 비워 두면 초안을 비움</span>' +
                '<label class="check"><input type="checkbox" name="parallel"' + (n.parallel ? ' checked' : '') + (isAdmin ? '' : ' disabled') + ' />앞 단계와 동시 진행 (선후 관계 없음 — 초안·간격을 앞 단계와 같은 기준일에서 셈)</label>' +
                // 참고값: 같은 유형·같은 이름 단계의 과거 리드타임(완료 과제, 서버가 표본이 충분할 때만 준다)
                (n.lead
                    ? '<div class="form-note" data-lead-hint>' + icon('chart') + '<span>완료 과제 ' + n.lead.count + '건의 평균 <b>' + n.lead.avgWorkDays + '근무일</b>' +
                      ' <span class="muted">(앞 단계 완료일부터 이 단계 완료일까지)</span></span>' +
                      (isAdmin ? '<button type="button" class="btn small" data-apply-lead="' + Math.round(n.lead.avgWorkDays) + '">평균 적용</button>' : '') + '</div>'
                    : '<span class="hint" data-lead-hint>완료된 과제가 쌓이면 이 단계의 과거 평균 기간을 함께 보여 줌</span>');
        }
        if (kind === 'holiday') html += field('date', '날짜', '<input name="date" type="date" required value="' + n.date + '" />');
        if (kind === 'user') {
            html += '<div class="field" data-field="orgUnitId" data-org-field><span class="label">소속</span><div class="field-row">' +
                '<select data-org-group aria-label="그룹"' + (isAdmin ? '' : ' disabled') + '></select>' +
                '<select data-org-part aria-label="파트"' + (isAdmin ? '' : ' disabled') + '></select></div>' +
                '<input type="hidden" name="orgUnitId" /></div>' +
                '<label class="check"><input type="checkbox" name="isAdmin"' + (n.isAdmin ? ' checked' : '') + ' />관리자 (기준 정보 변경·과제 삭제)</label>' +
                // 메일 요약 받는 주소 — 관리자만 보고 정한다(IP 식별이라 본인 입력은 가로채기 위험)
                (isAdmin ? field('email', '메일 주소 <span class="opt">선택</span>', '<div class="ip-add"><input name="email" type="text" inputmode="email" maxlength="' + (fieldLimits.email || '') + '" autocomplete="off" placeholder="name@company.com" value="' + esc(n.email || '') + '" />' +
                    '<button type="button" class="btn" data-test-mail>' + icon('mail') + '시험 메일</button></div>') +
                    '<span class="hint">하루 한 번 받을 메일 요약(읽지 않은 알림, 내 작업의 지연·임박)의 주소. 시험 메일로 메일 서버 설정을 확인할 수 있음</span>' : '') +
                '<div class="field" data-field="ip"><span class="label">접속 IP</span><ul class="ip-list" data-ips>' + ipItems(n) + '</ul>' +
                (isAdmin ? '<div class="ip-add"><input name="newIp" maxlength="' + (fieldLimits.ip || '') + '" inputmode="decimal" autocomplete="off" placeholder="IP 주소 (예: 10.1.2.3)" aria-label="연결할 IP 주소" />' +
                    '<button type="button" class="btn" data-add-ip>' + icon('plus') + '연결</button></div>' +
                    '<span class="hint">관리자는 이름 등록 화면에서 새 PC 를 연결할 수 없음. PC 를 바꾼 관리자는 여기서 IP 추가</span>' : '') +
                '</div>';
            // 사용자 정리: 맡은 일(진행 과제·미완료 작업)과 합치기
            if (AdminPeople.loadText(n)) html += '<p class="hint" data-user-load>지금 맡은 일: ' + esc(AdminPeople.loadText(n)) + '</p>';
            if (isAdmin) html += '<div class="form-actions start"><button type="button" class="btn small" data-merge>' + icon('link') + '다른 사용자로 합치기</button></div>';
        }

        var isRemovable = removable(level);
        var canDelete = isAdmin && deletable(level);
        var blocked = canDelete ? deleteBlocked(n, level) : null;
        // 사용 중지와 삭제의 차이를 시트 아래에 적어 둔다 — 고르기 전에 무엇이 남는지 알 수 있게
        if (canDelete) html += '<p class="hint" data-delete-hint>' + (blocked ? esc(blocked)
            : '사용 중지는 기존 ' + (kind === 'org' ? '사용자' : kind === 'reason' ? '기록' : '과제') + '에 그대로 두고 새로 고를 때만 숨김. ' +
              (conf().byName ? '삭제는 목록에서 삭제. 기존 과제에 적힌 이름은 그대로 남음' : '삭제는 항목을 삭제(쓰는 곳이 없을 때만)')) + '</p>';
        App.sheet({
            title: c.levels[level - 1] + ' · ' + n.name,
            html: html,
            primary: isAdmin ? '저장' : null,
            danger: !isAdmin ? null : {
                label: isRemovable ? '삭제' : (n.active ? '사용 중지' : '다시 사용'),
                onClick: async function (sheet) {
                    // 맡은 일이 있는 사용자를 사용 중지하면 이관 시트로 — 담당이 사용 중지된 사람으로 남지 않게
                    if (kind === 'user' && n.active && AdminPeople.hasLoad(n)) {
                        sheet.close();
                        AdminPeople.openReassign(n, nodes, change);
                        return;
                    }
                    if (isRemovable) {
                        var ok = await App.confirm({ title: '삭제', message: '"' + n.name + '" 항목을 삭제함. 되돌릴 수 없음', verb: '삭제' });
                        if (!ok) return;
                    }
                    try {
                        // 원하는 상태를 실어 보낸다 — 서버는 뒤집지 않고 그 값으로 맞춘다(두 번 눌러도·오래된 화면에서 눌러도 반대로 되지 않게)
                        var r = await change('Toggle', { kind: kind, level: level, id: id, dir: 0, active: isRemovable ? null : !n.active });
                        sheet.close();
                        if (!r.notice) App.toast(isRemovable ? '삭제 완료' : (n.active ? '사용 중지함. 기존 과제에는 그대로 표시됨' : '다시 사용함'));
                    } catch (err) { sheet.setError(err.message, err.field); }
                }
            },
            remove: !canDelete ? null : {
                label: '삭제',
                disabled: !!blocked,
                title: blocked || '',
                onClick: async function (sheet) {
                    var ok = await App.confirm({ title: '삭제', message: deleteMessage(n), verb: '삭제' });
                    if (!ok) return;
                    try {
                        var r = await change('Delete', { kind: kind, level: level, id: id, dir: 0 });
                        sheet.close();
                        if (!r.notice) App.toast('삭제 완료');
                    } catch (err) { sheet.setError(err.message, err.field); }
                }
            },
            onOpen: function (form, sheet) {
                if (kind === 'category' && level === 1) AdminTemplates.bindTitleRule(form, n, url);
                var lead = form.querySelector('[data-apply-lead]');
                if (lead) lead.addEventListener('click', function () {
                    form.elements.defaultWorkDays.value = lead.dataset.applyLead;
                    form.elements.defaultWorkDays.dispatchEvent(new Event('input', { bubbles: true }));
                });
                if (kind !== 'user') return;
                var merge = form.querySelector('[data-merge]');
                if (merge) merge.addEventListener('click', function () {
                    sheet.close();
                    AdminPeople.openMerge(n, nodes, change);
                });
                OrgPicker.bind(orgs, form.querySelector('[data-org-group]'), form.querySelector('[data-org-part]'),
                    form.elements.orgUnitId, form.querySelector('[data-org-field]'), n.orgUnitId);
                bindIps(form, sheet, level, id);
                var test = form.querySelector('[data-test-mail]');
                if (test) test.addEventListener('click', function () {
                    App.busy(test, async function () {
                        sheet.setError(null);       // 앞의 오류(저장 실패 등)를 지우고 이번 결과만 보인다
                        try {
                            await App.post(url('TestMail'), { email: form.elements.email.value });
                            sheet.setError(null);
                            App.toast(form.elements.email.value.trim() + ' 로 시험 메일을 보냄');
                        } catch (err) { sheet.setError(err.message, err.field); }
                    });
                });
            },
            onSubmit: async function (form) {
                var f = form.elements;
                var days = f.defaultWorkDays ? f.defaultWorkDays.value.trim() : '';
                if (days !== '' && !/^\d+$/.test(days)) {
                    var bad = new Error('기본 기간은 0 이상의 정수(근무일)로 입력');
                    bad.field = 'defaultWorkDays';
                    throw bad;
                }
                var saved = await change('Save', {
                    kind: kind, level: level, id: id, parentId: n.parentId,
                    name: f.name.value,
                    country: f.country ? f.country.value : null,
                    oceanLeadDays: f.oceanLeadDays ? +f.oceanLeadDays.value : null,
                    subKind: f.subKind ? f.subKind.value : null,
                    orgUnitId: f.orgUnitId && f.orgUnitId.value ? +f.orgUnitId.value : null,
                    isAdmin: f.isAdmin ? f.isAdmin.checked : null,
                    date: f.date ? f.date.value : null,
                    defaultWorkDays: days === '' ? null : +days,
                    email: f.email ? f.email.value : null,
                    parallel: f.parallel ? f.parallel.checked : null,
                    shortName: f.shortName ? f.shortName.value : null,
                    titleRule: f.titleRule ? f.titleRule.value : null
                });
                if (!saved.notice) App.toast('저장 완료');
            }
        });
    }

    // 사용자 시트의 IP 연결·해제. 저장 단추와 따로 바로 반영한다
    function bindIps(form, sheet, level, id) {
        var input = form.elements.newIp;
        var box = form.querySelector('[data-ips]');
        function refresh() {
            var n = find(level, id);
            if (n) box.innerHTML = ipItems(n);
        }
        async function add() {
            try {
                await change('AddIp', { userId: id, ip: input.value });
                input.value = '';
                sheet.setError(null);
                refresh();
                input.focus();
                App.toast('IP 연결 완료');
            } catch (err) { sheet.setError(err.message, err.field); }
        }
        if (input) {
            form.querySelector('[data-add-ip]').addEventListener('click', add);
            // 입력란에서 Enter 는 시트 저장이 아니라 IP 연결
            input.addEventListener('keydown', function (e) { if (e.key === 'Enter') { e.preventDefault(); add(); } });
        }
        box.addEventListener('click', async function (e) {
            var t = e.target.closest('[data-remove-ip]');
            if (!t) return;
            var ip = t.dataset.removeIp;
            var ok = await App.confirm({ title: 'IP 연결 해제', message: ip + ' 연결을 해제함. 그 기기에서 다시 접속하면 이름을 새로 등록해야 함', verb: '연결 해제' });
            if (!ok) return;
            try {
                await change('RemoveIp', { userId: id, ip: ip });
                sheet.setError(null);
                refresh();
                App.toast('IP 연결 해제 완료');
            } catch (err) { sheet.setError(err.message, err.field); }
        });
    }

    // ── 이벤트 ──────────────────────────────────────────────────────
    document.querySelectorAll('#admin-tabs [data-kind]').forEach(function (b) {
        b.addEventListener('click', function () {
            kind = b.dataset.kind;
            selected = {};
            holidayNotice = null;
            document.querySelectorAll('#admin-tabs [data-kind]').forEach(function (x) {
                x.classList.toggle('on', x === b);
                x.setAttribute('aria-selected', x === b ? 'true' : 'false');
            });
            load();
        });
    });

    AdminPeople.bind(body);

    // 손잡이 끌기로 순서 변경 — 놓은 자리에 있던 항목의 자리로 옮긴다(같은 상위 안에서만)
    App.dragSort(body, {
        item: '.node[data-mv]',
        drop: async function (src, mark) {
            var m = src.dataset.mv.split(':');
            var place = App.dragPlace(src, mark, '.node[data-mv]', function (x) { return +x.dataset.mv.split(':')[1]; });
            if (!place) return;
            try { await change('Move', { kind: kind, level: +m[0], id: +m[1], dir: place.dir, toId: place.toId }); }
            catch (err) { App.toast(err.message, 'error'); }
        }
    });

    body.addEventListener('click', async function (e) {
        if (conf().custom) return;
        var t;
        if ((t = e.target.closest('[data-year]'))) {
            holidayYear = +t.dataset.year;
            render();
            return;
        }
        if (e.target.closest('[data-paste]')) { openPaste(); return; }
        if (e.target.closest('[data-csv]')) { openCsv(); return; }
        if ((t = e.target.closest('[data-tw-add]'))) { openTemplateWork(+t.dataset.twAdd, null); return; }
        if ((t = e.target.closest('[data-tw-edit]'))) { openTemplateWork(null, +t.dataset.twEdit); return; }
        if ((t = e.target.closest('.node-actions [data-edit]'))) {
            var p = t.dataset.edit.split(':');
            openEdit(+p[0], +p[1]);
            return;
        }
        if ((t = e.target.closest('[data-select]'))) {
            var s = t.dataset.select.split(':');
            var level = +s[0], id = +s[1];
            if (level < conf().levels.length) {
                // 하위가 있는 단계: 선택해서 다음 열을 연다
                selected[level] = id;
                for (var l = level + 1; l <= conf().levels.length; l++) delete selected[l];
                render();
            } else {
                openEdit(level, id);
            }
        }
    });

    body.addEventListener('submit', async function (e) {
        if (conf().custom) return;
        var quick = e.target.closest('[data-tw-quick]');
        if (quick) {
            e.preventDefault();
            var stageId = +quick.dataset.twQuick;
            var stage = find(2, stageId);
            var last = templateWorksOf(stageId).slice(-1)[0];
            try {
                await change('Save', {
                    kind: kind, level: 4, id: null, parentId: stageId, name: quick.elements.name.value,
                    offsetWorkDays: last ? (last.offsetWorkDays || 0) + (last.durationWorkDays || 1) : 0,
                    durationWorkDays: stage && stage.defaultWorkDays ? Math.min(stage.defaultWorkDays, 999) : 5,
                    predecessorId: last ? last.id : null
                });
                App.toast('기본 작업 추가 완료');
                refocus('[data-tw-quick="' + stageId + '"]');
            } catch (err) { App.toast(err.message, 'error'); }
            return;
        }
        var form = e.target.closest('[data-add]');
        if (!form) return;
        e.preventDefault();
        var level = +form.dataset.add;
        // 공휴일은 넣은 날의 연도를 보인다 (다른 해에 넣으면 지금 칩에서는 안 보인다)
        if (kind === 'holiday' && form.elements.date && form.elements.date.value) holidayYear = +form.elements.date.value.slice(0, 4);
        try {
            await change('Save', {
                kind: kind, level: level, id: null,
                parentId: level === 1 ? null : selected[level - 1],
                name: form.elements.name.value,
                date: form.elements.date ? form.elements.date.value : null
            });
            refocus('[data-add="' + level + '"]');
        } catch (err) { App.toast(err.message, 'error'); }
    });

    // 이름을 적고 Enter 로 추가하면 다시 그린 같은 입력칸에 커서를 돌려 이어서 적게 한다(공휴일은 날짜 칸부터)
    function refocus(formSel) {
        var input = body.querySelector('form' + formSel + ' input');
        if (input) input.focus();
    }

    // 다른 화면(서버 상태의 첫 설정 점검표 등)에서 /Admin#holiday 처럼 탭을 정해 들어올 수 있다
    function tabFromHash() {
        var k = location.hash.slice(1);
        return KINDS[k] ? document.querySelector('#admin-tabs [data-kind="' + k + '"]') : null;
    }
    window.addEventListener('hashchange', function () {
        var t = tabFromHash();
        if (t && t.dataset.kind !== kind) t.click();
    });
    var startTab = tabFromHash();
    if (startTab) startTab.click(); else load();
})();
