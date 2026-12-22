// 과제 상세: 요약, 단계 진행, 일정(간트/목록), 정보, 자료, 활동 + 단계·작업 편집 시트
(function () {
    'use strict';

    var data = App.data();
    var LIM = data.limits || {};     // 입력 길이 상한 (서버 Limits)
    var REASONS = data.reasons || []; // 일정 변경 사유 분류 [{id, name}] — 사유 시트의 '분류'(선택). 변경 분석의 원인 파레토
    var P = data.project;
    var today = data.today;
    // 알릴 사람으로 고를 수 있는 사람 [{id, name}]과 '새 활동' 기준(상세를 연 때 서버가 정한 since — 마지막으로 본 시각)
    var people = data.people || [];
    var seen = data.seen || {};
    var D = App.d, esc = App.esc, icon = App.icon;

    var view = App.pref.get('detail.view', '') || (App.isMobile() ? 'list' : 'gantt');
    var zoom = App.pref.get('detail.zoom', 'week');
    var showBaseline = App.pref.get('detail.baseline', '1') === '1';
    var showLinks = App.pref.get('detail.links', '1') === '1';
    var collapsed = {};
    try { JSON.parse(App.pref.get('detail.collapsed.' + P.id, '[]')).forEach(function (id) { collapsed[id] = true; }); } catch (e) { /* 무시 */ }
    var gantt = null;
    var tab = 'schedule';

    var $ = function (id) { return document.getElementById(id); };
    // 계획 일정 비교 차수(null = 최신). 모든 요청 주소에 붙여, 저장 뒤 서버가 돌려주는 과제도 같은 차수 기준으로 '+n일'을 세게 한다
    var compare = P.compareNo == null ? null : P.compareNo;
    function compareQuery() { return compare == null ? '' : '&compare=' + compare; }
    var detailUrl = function (handler) { return App.url('/Projects/Detail?handler=' + handler) + compareQuery(); };

    // 근무일 수·휴일 안내·의존 밀기는 서버가 계산한다(미리보기 ?handler=Preview). 화면의 휴일 판정은 간트 음영(gantt.js)에만 쓴다

    // 진행 중인 변경 요청 수 — 그동안은 '다른 사용자가 바꿈' 확인을 하지 않는다(내 저장을 남의 변경으로 착각하지 않게)
    var pending = 0;

    // 서버가 준 한국 날짜로 화면의 '오늘'을 맞춘다 (오래 열어 둔 화면이 어제 날짜로 저장하지 않게)
    function takeToday(r) {
        if (r && r.today && r.today !== today) {
            today = r.today;
            App.setToday(r.today);
        }
    }

    // 최신 과제를 다시 읽어 그린다 (동시 수정 뒤, 날짜가 바뀐 뒤, '새로 고침' 띠)
    function reload() {
        return App.get(detailUrl('Data') + '&id=' + P.id).then(function (r) {
            takeToday(r);
            P = r.project;
            renderAll(true);
            clearBanner();
            return r;
        });
    }

    // 변경 요청 → 서버가 돌려준 최신 과제로 화면 전체를 다시 그린다.
    // 다른 사람이 먼저 고쳤으면(409) 최신 내용을 다시 읽어 보여 주고, 오류는 그대로 올려 시트에 표시한다
    // (시트는 onConflict 에서 최신 버전으로 바꿔 같은 시트에서 다시 저장할 수 있게 한다)
    function api(handler, body) {
        return change(App.post(detailUrl(handler), body));
    }

    // 변경 요청 하나(저장·올리기 등)의 공통 처리: 응답이 올 때까지 변경 확인을 쉬고(pending), 응답의 최신 과제·오늘로 다시 그리고,
    // '다른 사용자가 바꿈' 띠를 지운다 (응답이 최신 과제이므로). 이 길을 거치지 않으면 내 변경을 남의 변경으로 알린다
    function change(request) {
        pending++;
        return request.then(function (r) {
            pending--;
            takeToday(r);
            if (r.project) { P = r.project; renderAll(true); clearBanner(); }
            return r;
        }, function (err) {
            pending--;
            if (err.data && err.data.conflict) {
                return reload().then(function () { throw err; }, function () { throw err; });
            }
            throw err;
        });
    }

    // 동시 수정 안내 (시트의 onConflict 가 돌려주는 문구)
    var CONFLICT = '다른 사용자가 먼저 수정함. 바뀐 값은 반영 완료. 확인 후 다시 저장';

    // 동시 수정 뒤 한 칸 맞추기 (세 갈래 비교): 시트를 연 때의 값(base)·최신 값(latest)·지금 입력 값.
    // 내가 손대지 않은 칸은 최신 값으로 바꿔 넣는다 — 그대로 다시 저장하면 다른 사람이 바꾼 값을 옛 값으로 되돌리기 때문이다.
    // 둘 다 바꾼 칸은 내 입력을 두고 상대 값을 옆에 보인다
    function mergeField(sheet, input, field, base, latest, shown) {
        base = base == null ? '' : String(base);
        latest = latest == null ? '' : String(latest);
        if (base === latest) return;
        var text = shown != null ? shown : (latest || '(비어 있음)');
        if (input && input.value === base) {
            input.value = latest;
            input.dispatchEvent(new Event('input', { bubbles: true }));
            sheet.conflictNote(field, text, true);
        } else {
            sheet.conflictNote(field, text, false);
        }
    }
    function userToday() { return App.userToday(); }

    // ── 표시용 조각 ─────────────────────────────────────────────────
    function chip(cls, iconName, text) { return App.chip({ cls: cls, icon: iconName, text: text }); }

    function signed(n) { return (n > 0 ? '+' : '') + n; }

    // 상태 칩은 서버가 정한다(Views.*Chip) — 목록·대시보드·Excel 과 같은 글자·색
    function stateChip(p) { return App.chip(p.chip); }
    function stageChip(s) { return App.chip(s.chip) + App.chip(s.dueChip); }
    function workChip(w) { return App.chip(w.chip); }

    // 비교 기준을 최신이 아닌 차수로 골랐으면 칩에 'n차'를 붙인다 (같은 '+n일'이라도 기준이 다르다)
    function slipChip(days) {
        if (days == null) return '';
        var label = P.compareNo != null ? P.compareNo + '차 계획 일정 ' : '계획 일정 ';
        if (days > 0) return chip('alarm', 'pin', label + signed(days) + '일');
        if (days < 0) return chip('ok', 'pin', label + signed(days) + '일');
        return chip('', 'pin', label + '유지');
    }

    function owners(w) {
        return [w.owner, w.coOwner].filter(Boolean).join(', ');
    }

    function stageById(id) {
        for (var i = 0; i < P.stages.length; i++) if (P.stages[i].id === id) return P.stages[i];
        return null;
    }

    function workById(id) {
        for (var i = 0; i < P.stages.length; i++) {
            var ws = P.stages[i].works;
            for (var j = 0; j < ws.length; j++) if (ws[j].id === id) return ws[j];
        }
        return null;
    }

    function allWorks() {
        var list = [];
        P.stages.forEach(function (s) { s.works.forEach(function (w) { list.push({ work: w, stage: s }); }); });
        return list;
    }

    // ── 요약 ────────────────────────────────────────────────────────
    function renderSummary() {
        $('p-title').textContent = P.title;
        document.title = P.title + ' · 과제 스케줄러';

        var period = P.startDate + ' ~ ' + (P.endTarget || '미정');
        var current = P.currentStage
            ? P.currentStage + (P.currentTarget ? ' (목표 ' + D.md(P.currentTarget) + ')' : ' (목표일 미정)')
            : '-';
        function meta(k, v) {
            return '<div class="meta-item"><span class="k">' + k + '</span><span class="v" title="' + esc(v) + '">' + esc(v) + '</span></div>';
        }

        var chips = chip('', null, P.category) + stateChip(P);
        if (P.baselineAt) chips += slipChip(P.slipDays);
        // 일정 경고는 '단계 목표일을 넘는 작업' 하나만 (사용자 요청 — 임계·예상 종료 표시 대신). 개수는 서버가 단계마다 센 값
        var beyond = P.stages.reduce(function (n, s) { return n + (s.beyondWorks || 0); }, 0);
        if (beyond > 0) chips += chip('warn', 'alert', '단계 넘는 작업 ' + beyond);

        var baselineBtn = '<button type="button" class="btn small" id="btn-baseline">' + icon('pin') + (P.baselineAt ? '계획 일정 다시 확정' : '계획 일정 확정') + '</button>';

        $('summary').innerHTML =
            '<div class="summary-top">' +
            '<div class="summary-chips">' + chips + '</div>' +
            '<div class="summary-actions">' +
            '<a class="btn small" href="' + App.url('/Projects/Edit?id=' + P.id) + '">' + icon('edit') + '수정</a>' +
            (P.state === 'done' ? '' : '<button type="button" class="btn small" id="btn-state">' + icon('flag') + '상태 변경</button>') +
            // 처음 확정은 꼭 거칠 일이라 밖에 두고, 다시 확정은 가끔 하는 일이라 모바일에서는 '더 보기' 안에 둔다
            (P.baselineAt ? '' : baselineBtn) +
            // 데스크톱에서는 한 줄에 다 보이고(display: contents), 좁은 화면에서만 '더 보기'로 접는다 — 단추가 네 줄을 차지하던 것을 줄인다
            '<div class="more"><button type="button" class="btn small more-btn" id="btn-more" aria-expanded="false" aria-controls="more-list">' + icon('more') + '더 보기</button>' +
            '<div class="more-list" id="more-list">' +
            // 계획 일정 다시 확정은 담당자·관리자만 (서버가 canRebaseline 으로 알려 준다)
            (P.baselineAt && P.canRebaseline ? baselineBtn : '') +
            '<button type="button" class="btn small" id="btn-clone">' + icon('copy') + '복제</button>' +
            '<a class="btn small" href="' + detailUrl('Excel') + '&id=' + P.id + '">' + icon('download') + 'Excel</a>' +
            '<a class="btn small" href="' + detailUrl('Pdf') + '&id=' + P.id + '">' + icon('download') + 'PDF</a>' +
            // 인쇄는 데스크톱에서 쓴다
            '<button type="button" class="btn small hide-sm" data-print>' + icon('print') + '인쇄</button>' +
            // 삭제는 '정보' 탭 맨 아래에만 있으면 찾기 어려워 머리 단추 줄에도 둔다 — 같은 시트(휴지통으로 보내기)를 연다
            (P.canDelete ? '<button type="button" class="btn small danger" id="btn-delete-top">' + icon('trash') + '삭제</button>' : '') +
            '</div></div>' +
            '</div></div>' +
            '<div class="summary-meta">' +
            meta('위치', P.corporation + (P.locationPath ? ' · ' + P.locationPath : '')) +
            meta('담당', P.owner + (P.ownerOrg ? ' (' + P.ownerOrg + ')' : '')) +
            meta('기간', period) +
            meta('현재 단계', current) +
            '</div>' +
            '<div class="summary-progress"><span class="progress" aria-hidden="true"><i style="width:' + P.progress + '%"></i></span>' +
            '<span class="num">' + P.progress + '%</span></div>';
    }

    // ── 단계 진행 표시 ──────────────────────────────────────────────
    var stepperPlaced = false;
    function renderStepper() {
        $('stepper').innerHTML = P.stages.map(function (s) {
            var ic = s.status === 'done' ? icon('check') : s.status === 'late' ? icon('alert') : s.status === 'current' ? icon('dot') : '';
            var date = s.completedDate ? '완료 ' + D.md(s.completedDate) : s.targetDate ? '목표 ' + D.md(s.targetDate) : '목표일 미정';
            var extra = [];
            if (s.slipDays) extra.push('계획 일정 ' + signed(s.slipDays) + '일');
            if (s.checkTotal) extra.push('체크 ' + s.checkDone + '/' + s.checkTotal);
            return '<button type="button" class="step ' + s.status + '" data-stage="' + s.id + '">' +
                '<span class="step-name">' + ic + esc(s.name) + '</span><span class="step-date">' + date + '</span>' +
                (extra.length ? '<span class="step-date">' + extra.join(' · ') + '</span>' : '') + '</button>';
        }).join('');
        // 좁은 화면에서는 단계 줄이 넘치므로 지금 단계가 보이게 민다. 저장할 때마다 다시 그려도 사용자가 민 자리는 지킨다
        if (!stepperPlaced) {
            stepperPlaced = true;
            App.showInRow($('stepper'), $('stepper').querySelector('.step.late, .step.current'));
        }
    }

    // ── 일정: 간트 ──────────────────────────────────────────────────
    var stageLane = { planTop: 11, planH: 12, actTop: 27, actH: 12 };

    function workBars(w) {
        var bars = [];
        if (showBaseline && w.baselineStart && w.baselineEnd) {
            bars.push({ from: w.baselineStart, to: w.baselineEnd, top: 4, h: 3, cls: 'base', title: '계획 일정 ' + w.baselineStart + ' ~ ' + w.baselineEnd });
        }
        // 목표 막대: 끝나지 않은 작업은 끌어서 옮기거나 양 끝을 늘릴 수 있다 (단계 완료로 끝난 작업도 끝난 것으로 본다)
        bars.push({
            from: w.planStart, to: w.planEnd, top: 10, h: 8, cls: 'plan' + (w.beyondStage > 0 ? ' beyond' : ''), anchor: true,
            drag: w.actualEnd || w.closedOn ? null : 'move', kind: 'workPlan',
            title: '목표 ' + w.planStart + ' ~ ' + w.planEnd + ' (근무일 ' + w.planWorkDays + '일)' + (w.beyondStage > 0 ? ' · 단계 목표일 +' + w.beyondStage + '일' : '')
        });
        var top = 22, h = 12;
        if (w.closedOn) {
            // 단계 완료로 함께 끝난 작업: 실적 막대는 단계 완료일에서 끊는다. 시작 기록이 없으면 실적 막대를 그리지 않는다
            if (w.actualStart) {
                bars.push({
                    from: w.actualStart, to: D.max(w.closedOn, w.actualStart), top: top, h: h, cls: 'done',
                    title: '실적 ' + w.actualStart + ' ~ (단계 완료 ' + w.closedOn + ')'
                });
            }
        } else if (w.actualStart) {
            if (w.actualEnd) {
                bars.push({
                    from: w.actualStart, to: w.actualEnd, top: top, h: h, cls: w.doneLate ? 'over' : 'done',
                    title: '실적 ' + w.actualStart + ' ~ ' + w.actualEnd + (w.doneLate ? ' (초과 완료)' : '')
                });
            } else {
                var end = D.max(today, w.actualStart);
                if (w.late && w.planEnd >= w.actualStart) {
                    bars.push({ from: w.actualStart, to: w.planEnd, top: top, h: h, cls: 'cur', title: '진행 중 ' + w.progress + '%' });
                    bars.push({ from: D.add(w.planEnd, 1), to: end, top: top, h: h, cls: 'late', title: '지연 ' + w.lateDays + '일' });
                } else {
                    bars.push({ from: w.actualStart, to: end, top: top, h: h, cls: w.late ? 'late' : 'cur', title: '진행 중 ' + w.progress + '%' });
                }
            }
        } else {
            // 아직 시작 전: 오늘 기준 예상 일정(서버의 전진 계산 — 시작일이 지났거나 선행이 늦어지면 뒤로)을 점선으로.
            // 예상이 목표보다 늦으면 노랑 점선(위험), 이미 목표 종료를 넘겼으면 그 사이를 지연 구간으로
            var es = w.expectedStart || w.planStart, ee = w.expectedEnd || w.planEnd;
            var shifted = es !== w.planStart || ee !== w.planEnd;
            bars.push({
                from: es, to: ee, top: top, h: h, cls: 'ghost' + (shifted ? ' fc' : ''),
                title: shifted
                    ? '예상 ' + es + ' ~ ' + ee + (w.expectedSlip > 0 ? ' (목표보다 ' + w.expectedSlip + '근무일 늦음)' : '') + (w.startLate ? ' · 시작 지연' : '')
                    : '시작 전'
            });
            if (w.late) {
                var lateTo = es > today ? today : D.add(es, -1);
                if (lateTo > w.planEnd) bars.push({ from: D.add(w.planEnd, 1), to: lateTo, top: top, h: h, cls: 'late', title: '지연 ' + w.lateDays + '일' });
            }
        }
        return bars;
    }

    function ganttRows() {
        var rows = [];
        P.stages.forEach(function (s, i) {
            var sideIcon = s.status === 'late' ? '<span class="alarm">' + icon('alert') + '</span>'
                : s.status === 'done' ? '<span class="ok">' + icon('check') + '</span>'
                : s.beyondWorks > 0 ? '<span class="warn" title="단계 목표일 넘는 작업 ' + s.beyondWorks + '개">' + icon('alert') + '</span>' : '';
            // 다른 과제 단계와의 연결이 어긋나면 (서버 판정). 자동으로 밀지 않는 위험 경고라 노랑 — 빨강은 지연 전용(단계 자체가 늦으면 위의 지연 표시)
            var crossBad = (s.crossLinks || []).filter(function (x) { return x.violated; });
            if (crossBad.length) sideIcon = '<span class="warn" title="' + esc(crossBad.map(function (x) { return crossLinkText(x) + ' · ' + crossViolationText(x); }).join('\n')) + '">' + icon('link') + '</span>' + sideIcon;
            var sub = s.completedDate ? '완료 ' + D.md(s.completedDate) : s.targetDate ? '목표 ' + D.md(s.targetDate) : '목표일 미정';
            if (s.autoTarget) sub += ' (작업 기준)';
            if (s.parallel) sub += ' · 앞 단계와 동시';
            if (s.status === 'late') sub += ' · 지연 ' + s.lateDays + '일';
            if (s.checkTotal) sub += ' · 체크 ' + s.checkDone + '/' + s.checkTotal;

            var bars = Gantt.stageBars(s, i, stageLane, false);
            // 미완료 단계의 목표 막대는 오른쪽 끝을 끌어 목표일을 바꿀 수 있다
            bars.forEach(function (b) { if (b.kind === 'plan' && !s.completedDate) b.drag = 'end'; });

            // 작업 기준 예상 종료 표시는 두지 않는다(사용자 요청) — 작업이 단계를 넘으면 이름 칸·작업 막대의 경고로 보인다
            var marks = [];
            if (showBaseline && s.baselineDate) {
                marks.push({ date: s.baselineDate, top: 4, cls: 'tick', title: '계획 일정 ' + s.baselineDate + (s.slipDays ? ' (' + signed(s.slipDays) + '일)' : '') });
            }
            rows.push({
                key: 's' + s.id, cls: 'stage', title: s.name, sub: sub, height: 50, reorder: true,
                side: sideIcon + '<span>' + s.progress + '%</span>',
                toggle: s.works.length ? { expanded: !collapsed[s.id] } : null,
                bars: bars, marks: marks,
                data: { stage: s.id }
            });
            if (collapsed[s.id]) return;
            s.works.forEach(function (w) {
                var side = '';
                if (w.depViolation) side += '<span class="alarm" title="선행 작업보다 먼저 시작">' + icon('link') + '</span>';
                else if (w.beyondStage > 0) side += '<span class="warn" title="단계 목표일 +' + w.beyondStage + '일">' + icon('alert') + '</span>';
                if (w.late) side += '<span class="alarm">' + icon('alert') + '</span>';
                else if (w.startLate) side += '<span class="warn" title="시작일이 지났는데 시작하지 않음">' + icon('clock') + '</span>';
                rows.push({
                    key: 'w' + w.id, cls: 'work', title: w.title, sub: owners(w), height: 42,
                    side: side + '<span>' + w.progress + '%</span>',
                    bars: workBars(w), data: { work: w.id },
                    // 끝난 작업도 선행은 될 수 있지만, 끝난 작업 앞에 새로 잇지는 않는다
                    linkFrom: true, linkTo: !w.actualEnd && !w.closedOn
                });
            });
        });
        return rows;
    }

    function ganttLinks() {
        if (!showLinks) return [];
        return (P.links || []).map(function (l) {
            var to = workById(l.to);
            var from = workById(l.from);
            var cls = to && to.depViolation ? 'bad' : '';
            var type = l.type || 'fs';
            return { from: 'w' + l.from, to: 'w' + l.to, cls: cls, type: type, data: { from: l.from, to: l.to },
                title: (from ? from.title : '') + ' → ' + (to ? to.title : '') + ' · ' + linkLabel(type, l.lag) + ' (누르면 수정)', fromSide: type === 'ss' ? 'start' : 'end', toSide: type === 'ff' ? 'end' : 'start' };
        });
    }

    // print: 인쇄할 때는 월 배율로 전체 일정을 종이 한 폭(fit)에 담는다
    function renderGantt(keepScroll, print) {
        gantt = Gantt.render($('gantt'), {
            rows: ganttRows(), links: ganttLinks(), today: today, holidays: data.holidays, zoom: print ? 'month' : zoom,
            fit: print ? PRINT_WIDTH : null,
            corner: '단계 · 작업', keepScroll: keepScroll && !print, empty: '단계 없음',
            onRowClick: function (r) {
                if (r.data.stage) openStageSheet(stageById(r.data.stage));
                else if (r.data.work) openWorkSheet(workById(r.data.work));
            },
            // 목표(계획) 막대 → 일정 칸, 실적·진행 막대 → 진행 칸으로 바로 연다
            onBarClick: function (r, bar) {
                if (!bar || bar.cls.indexOf('base') === 0) return false;
                var tab = bar.kind === 'plan' || bar.kind === 'workPlan' ? 'plan' : 'progress';
                if (r.data.stage) openStageSheet(stageById(r.data.stage), tab);
                else if (r.data.work) openWorkSheet(workById(r.data.work), null, tab);
                else return false;
                return true;
            },
            onReorder: function (from, target, after) { reorderStages(from.data.stage, target.data.stage, after); },
            onToggle: function (r) {
                var id = r.data.stage;
                if (collapsed[id]) delete collapsed[id]; else collapsed[id] = true;
                App.pref.set('detail.collapsed.' + P.id, JSON.stringify(Object.keys(collapsed).map(Number)));
                renderGantt(true);
            },
            onBarDrag: function (r, bar, range) {
                if (r.data.work) openPlanChange(workById(r.data.work), range.from, range.to);
                else if (r.data.stage) openTargetChange(stageById(r.data.stage), range.to);
            },
            onLink: function (a, b) { openLinkSheet(a.data.work, b.data.work); },
            onLinkClick: function (l) { openLinkSheet(l.data.from, l.data.to); }
        });
    }

    // ── 단계 순서: 끌어 놓기·정렬 ───────────────────────────────────
    // 끌어 놓은 단계를 대상 단계 앞(after=false)·뒤에 두고, 바뀐 순서 전체를 보낸다(서버가 자리가 바뀐 단계의 버전을 확인한다)
    function reorderStages(id, targetId, after) {
        if (id === targetId) return;
        var ids = P.stages.map(function (x) { return x.id; });
        var next = ids.filter(function (x) { return x !== id; });
        next.splice(next.indexOf(targetId) + (after ? 1 : 0), 0, id);
        if (next.join() === ids.join()) return;
        api('ReorderStages', {
            projectId: P.id,
            order: next.map(function (x) { return { id: x, version: stageById(x).version }; })
        }).then(function () { App.toast('단계 순서 변경 완료'); },
            function (err) { App.toast(err.message, 'error'); });
    }

    function sortStages(by) {
        api('SortStages', { projectId: P.id, by: by }).then(function () { App.toast(by === 'end' ? '종료순으로 정렬 완료' : '시작순으로 정렬 완료'); },
            function (err) { App.toast(err.message, 'error'); });
    }

    // 목록의 단계 카드 끌어 놓기 (간트는 gantt.js 가 같은 일을 한다). 포인터 이벤트라 모바일에서도 손잡이로 옮긴다
    App.dragSort($('schedule-list'), {
        item: '[data-stage-card]',
        drop: function (src, mark) { reorderStages(+src.dataset.stageCard, +mark.el.dataset.stageCard, mark.after); }
    });

    // ── 일정: 목록 ──────────────────────────────────────────────────
    function renderList() {
        var titles = {};
        allWorks().forEach(function (x) { titles[x.work.id] = x.work.title; });

        var html = P.stages.map(function (s) {
            var dates = (s.targetDate ? '목표 ' + D.md(s.targetDate) : '목표일 미정') + (s.autoTarget ? ' (작업 기준)' : '') +
                (s.completedDate ? '<br>완료 ' + D.md(s.completedDate) : '') +
                (s.slipDays ? '<br>계획 일정 ' + signed(s.slipDays) + '일' : '');
            var warn = s.beyondWorks > 0
                ? '<div class="stage-warn">' + icon('alert') + '단계 목표일 넘는 작업 ' + s.beyondWorks + '개</div>'
                : '';
            var cross = (s.crossLinks || []).length ? '<div class="stage-cross">' + crossChips(s) + '</div>' : '';
            var works = s.works.map(function (w) {
                // 시작 전인데 오늘 기준 예상이 목표와 다르면 함께 보인다 (서버의 전진 계산)
                var expected = !w.actualStart && !w.closedOn && w.expectedStart && (w.expectedStart !== w.planStart || w.expectedEnd !== w.planEnd)
                    ? ' · 예상 ' + D.md(w.expectedStart) + '~' + D.md(w.expectedEnd) + (w.expectedSlip > 0 ? ' (+' + w.expectedSlip + '근무일)' : '')
                    : '';
                var range = '목표 ' + D.md(w.planStart) + '~' + D.md(w.planEnd) + ' (' + w.planWorkDays + '일)' + expected +
                    (w.actualStart ? ' · 실적 ' + D.md(w.actualStart) + '~' + (w.actualEnd ? D.md(w.actualEnd) : w.closedOn ? '(단계 완료 ' + D.md(w.closedOn) + ')' : '') : '');
                var who = owners(w);
                var pre = incomingLinks(w.id).map(function (l) {
                    return titles[l.from] ? titles[l.from] + (l.type !== 'fs' || l.lag ? '(' + linkLabel(l.type, l.lag) + ')' : '') : '';
                }).filter(Boolean);
                var chips = workChip(w);
                if (w.depViolation) chips += chip('alarm', 'link', '선행보다 이름');
                else if (w.beyondStage > 0) chips += chip('warn', 'alert', '단계 +' + w.beyondStage + '일');
                return '<li><button type="button" class="work-item" data-work="' + w.id + '">' +
                    '<span class="work-title">' + esc(w.title) + '</span><span class="work-chips">' + chips + '</span>' +
                    '<span class="work-meta">' + (who ? esc(who) + ' · ' : '') + range +
                    (pre.length ? ' · 선행: ' + esc(pre.join(', ')) : '') + '</span>' +
                    '<span class="work-progress"><span class="progress" aria-hidden="true"><i style="width:' + w.progress + '%"></i></span>' +
                    '<span class="num">' + w.progress + '%</span></span></button></li>';
            }).join('');
            return '<section class="stage-card ' + s.status + '" data-stage-card="' + s.id + '">' +
                '<div class="stage-top"><span class="drag-grip stage-grip" title="끌어서 순서 변경" aria-hidden="true">' + icon('grip') + '</span>' +
                '<button type="button" class="stage-head" data-stage="' + s.id + '"><h3>' + esc(s.name) + '</h3>' + stageChip(s) +
                (s.parallel ? chip('', null, '앞 단계와 동시') : '') +
                (s.checkTotal ? chip(s.checkDone === s.checkTotal ? 'ok' : '', 'tasks', '체크 ' + s.checkDone + '/' + s.checkTotal) : '') +
                '<span class="stage-dates">' + dates + '</span></button></div>' + warn + cross +
                (works ? '<ul class="work-list">' + works + '</ul>' : '') +
                // 끝난 단계에는 작업을 더할 일이 드물어 단추를 두지 않는다(위 '작업' 단추와 단계 창에서는 여전히 넣을 수 있다)
                (s.completedDate ? '' : '<div class="stage-foot"><button type="button" class="btn small" data-add-work="' + s.id + '">' + icon('plus') + '작업</button>' +
                '<button type="button" class="btn small" data-add-works="' + s.id + '">' + icon('tasks') + '여러 개 추가</button></div>') +
                '</section>';
        }).join('');
        $('schedule-list').innerHTML = html || '<div class="card"><p class="empty">단계 없음</p></div>';
    }

    function setPressed(id, on) {
        $(id).classList.toggle('on', on);
        $(id).setAttribute('aria-pressed', on ? 'true' : 'false');
    }

    function renderSchedule(keepScroll) {
        var isGantt = view === 'gantt', isTable = view === 'table';
        $('schedule-gantt').hidden = !isGantt;
        $('schedule-list').hidden = view !== 'list';
        $('schedule-table').hidden = !isTable;
        ['zoom', 'go-today', 'show-baseline', 'show-links'].forEach(function (id) { $(id).hidden = !isGantt; });
        // 표 편집에서는 표가 단계 일정 편집·정렬을 대신한다
        ['stage-sort', 'edit-schedule'].forEach(function (id) { $(id).hidden = isTable; });
        document.querySelectorAll('#view-mode [data-view]').forEach(function (b) {
            b.classList.toggle('on', b.dataset.view === view);
            b.setAttribute('aria-pressed', b.dataset.view === view ? 'true' : 'false');
        });
        document.querySelectorAll('#zoom [data-zoom]').forEach(function (b) {
            b.classList.toggle('on', b.dataset.zoom === zoom);
            b.setAttribute('aria-pressed', b.dataset.zoom === zoom ? 'true' : 'false');
        });
        setPressed('show-baseline', showBaseline);
        setPressed('show-links', showLinks);
        // 재계획: 예측과 목표가 다른 미착수 작업이 있을 때만 (서버가 센 수)
        $('replan').hidden = !(P.replanCount > 0);
        $('replan-count').textContent = P.replanCount > 0 ? String(P.replanCount) : '';
        if (isTable) $('replan').hidden = true;
        if (tab !== 'schedule') return;      // 숨겨진 상태에서는 폭을 잴 수 없다
        if (isGantt) renderGantt(keepScroll);
        else if (isTable) TableEdit.show(tableCtx());
        else renderList();
    }

    // 표 편집(table-edit.js)에 넘기는 것: 저장은 다른 변경과 같은 길(api → 최신 과제로 다시 그림)
    function tableCtx() {
        return { host: $('schedule-table'), project: function () { return P; }, api: api, url: detailUrl, me: data.me.name, reasons: REASONS };
    }

    // ── 정보 ────────────────────────────────────────────────────────
    function renderInfo() {
        function row(k, v) { return '<dt>' + k + '</dt><dd>' + (v ? esc(v) : '<span class="muted">-</span>') + '</dd>'; }
        var items = P.categoryKind === 'container' ? P.containers : P.equipments;
        var itemTitle = P.categoryKind === 'container' ? '용기 내역' : '기기 내역';
        var itemHtml = '';
        if (P.categoryKind !== 'general') {
            var total = (items || []).reduce(function (a, b) { return a + b.quantity; }, 0);
            itemHtml = '<section class="card"><header class="card-head"><h2>' + itemTitle + '</h2><span class="count">' + total + '</span></header>' +
                (items && items.length
                    ? '<table class="simple-table"><thead><tr><th>종류</th><th class="r">수량</th><th>비고</th></tr></thead><tbody>' +
                    items.map(function (it) {
                        return '<tr><td>' + esc(it.name) + '</td><td class="r">' + it.quantity + '</td><td>' + esc(it.note || '') + '</td></tr>';
                    }).join('') + '</tbody></table>'
                    : '<p class="empty">내역 없음</p>') +
                '</section>';
        }
        compare = P.compareNo == null ? null : P.compareNo;
        var baseline = P.baselineAt
            ? (P.compareNo != null ? P.compareNo + '차 · ' : '') +
              App.time(P.baselineAt) + ' 확정' + (P.baselineEnd ? ' · 종료 ' + P.baselineEnd : '') + (P.slipDays != null ? ' · 현재 ' + signed(P.slipDays) + '일' : '')
            : null;
        // 삭제 단추는 관리자에게만 — 서버가 canDelete 로 알려 준다. 그 밖의 사람은 '중단'으로 접는 길을 같은 자리에 보인다
        var danger = P.canDelete
            ? '<section class="card danger-zone"><div><h3>과제 삭제</h3>' +
              '<p class="muted">휴지통으로 이동 (보관 기간 안에는 복원 가능)</p></div>' +
              '<span class="spacer"></span><button type="button" class="btn danger" id="btn-delete">' + icon('trash') + '과제 삭제</button></section>'
            : (P.state === 'done' || P.state === 'dropped' ? ''
                : '<section class="card danger-zone"><div><h3>과제 중단</h3>' +
                  '<p class="muted">진행하지 않을 과제는 중단으로 바꿈 (삭제는 관리자만)</p></div>' +
                  '<span class="spacer"></span><button type="button" class="btn danger" id="btn-drop">' + icon('flag') + '과제 중단</button></section>');
        $('tab-info').innerHTML =
            '<div class="info-grid"><section class="card"><header class="card-head"><h2>기본 정보</h2></header><dl class="dl">' +
            row('유형', P.category) +
            row('위치', P.corporation + (P.locationPath ? ' · ' + P.locationPath : '')) +
            row('담당', P.owner + (P.ownerOrg ? ' (' + P.ownerOrg + ')' : '')) +
            row('착수일', P.startDate) +
            row('목표 종료', P.endTarget) +
            row('계획 일정', baseline) +
            row('목표일 변경', P.targetChanges ? P.targetChanges + '회' : null) +
            row('협력사', P.vendor) +
            row('등록', (P.createdBy || '') + (P.createdAt ? ' · ' + App.time(P.createdAt) : '')) +
            row('설명', P.description) +
            '</dl></section>' + baselineCard() + itemHtml + '</div>' + danger;
    }

    // 계획 일정 차수 이력: 차수·시각·사람·사유와 비교 기준 고르기. 고른 차수 대비 '+n일'은 서버가 다시 센다(?compare=n)
    function baselineCard() {
        var rounds = P.baselines || [];
        if (!rounds.length) return '';
        var latest = rounds[0].no;
        var options = '<option value="">최신 (' + latest + '차)</option>' + rounds.slice(1).map(function (b) {
            var name = b.no === latest - 1 ? '직전 (' + b.no + '차)' : b.no + '차';
            return '<option value="' + b.no + '"' + (P.compareNo === b.no ? ' selected' : '') + '>' + name + ' · ' + esc(App.time(b.at)) + '</option>';
        }).join('');
        return '<section class="card baseline-card" id="baseline-card"><header class="card-head"><h2>계획 일정 이력</h2><span class="count">' + rounds.length + '</span></header>' +
            (rounds.length > 1
                ? '<label class="field baseline-compare"><span class="label">비교 기준</span><select id="baseline-compare">' + options + '</select></label>'
                : '') +
            '<ol class="baseline-list">' + rounds.map(function (b) {
                var on = (P.compareNo == null ? latest : P.compareNo) === b.no;
                return '<li' + (on ? ' class="on" aria-current="true"' : '') + ' data-baseline-no="' + b.no + '">' +
                    '<span class="baseline-no num">' + b.no + '차</span>' +
                    '<span class="row-main"><span class="row-title">' + App.timeTag(b.at) + ' · ' + esc(b.user) +
                    (on ? ' ' + chip('accent', 'pin', '비교 중') : '') + '</span>' +
                    (b.reason ? '<span class="row-sub">' + esc(b.reason) + '</span>' : '') + '</span></li>';
            }).join('') + '</ol></section>';
    }

    // ── 자료(첨부) ──────────────────────────────────────────────────
    function fileUrl(id, inline) {
        return App.url('/Projects/Files?handler=Download&id=' + id + (inline ? '&inline=true' : ''));
    }

    // 과제 첨부 합계 — 상한(Storage:ProjectMaxMB)을 정했으면 함께 보인다. 상한 검사는 서버가 한다
    function renderFilesTotal(list) {
        var box = $('files-total');
        if (!box) return;
        var cap = data.upload && data.upload.projectMaxMB;
        var used = list.reduce(function (n, a) { return n + (a.size || 0); }, 0);
        box.hidden = !list.length && !cap;
        box.textContent = '첨부 합계 ' + App.size(used) + (cap ? ' / 과제 상한 ' + cap + 'MB' : '');
    }

    function renderFiles() {
        var list = P.attachments || [];
        $('files-count').textContent = list.length ? String(list.length) : '';
        renderFilesTotal(list);
        $('file-stage').innerHTML = '<option value="">과제 전체</option>' + P.stages.map(function (s) {
            return '<option value="' + s.id + '">' + esc(s.name) + '</option>';
        }).join('');
        if (!list.length) {
            $('files').innerHTML = '<li class="files-empty muted">자료 없음</li>';
            return;
        }
        $('files').innerHTML = list.map(function (a) {
            var stage = a.stageId ? stageById(a.stageId) : null;
            return '<li><span class="feed-ic">' + icon('file') + '</span>' +
                '<span class="row-main"><a class="row-title" href="' + fileUrl(a.id) + '">' + esc(a.fileName) + '</a>' +
                '<span class="row-sub">' + App.size(a.size) + ' · ' + esc(a.uploadedBy) + ' · ' + App.timeTag(a.uploadedAt) +
                (stage ? ' · ' + esc(stage.name) : '') + '</span></span>' +
                (a.previewable ? '<button type="button" class="btn icon small" data-preview="' + a.id + '" aria-label="미리보기" title="미리보기">' + icon('eye') + '</button>' : '') +
                '<a class="btn icon small" href="' + fileUrl(a.id) + '" aria-label="내려받기" title="내려받기">' + icon('download') + '</a>' +
                (a.canDelete ? '<button type="button" class="btn icon small" data-delete-file="' + a.id + '" aria-label="삭제" title="삭제">' + icon('trash') + '</button>' : '') + '</li>';
        }).join('');
    }

    function previewFile(id) {
        var a = (P.attachments || []).filter(function (x) { return x.id === id; })[0];
        if (!a) return;
        var src = fileUrl(id, true);
        App.sheet({
            title: a.fileName,
            wide: true,
            html: a.contentType === 'application/pdf'
                ? '<iframe class="preview-frame" src="' + src + '" title="' + esc(a.fileName) + '"></iframe>'
                : '<img class="preview-img" src="' + src + '" alt="' + esc(a.fileName) + '" />'
        });
    }

    async function deleteFile(id) {
        var a = (P.attachments || []).filter(function (x) { return x.id === id; })[0];
        if (!a) return;
        var ok = await App.confirm({ title: '첨부 삭제', message: '"' + a.fileName + '" 파일 삭제 (되돌릴 수 없음)', verb: '삭제' });
        if (!ok) return;
        try {
            await api('DeleteFile', { id: id });
            App.toast('삭제 완료');
        } catch (err) { App.toast(err.message, 'error'); }
    }

    // ── 활동 ────────────────────────────────────────────────────────
    function feedIcon(type) {
        if (type === 'comment') return ['comment', 'comment'];
        if (type === 'targetChanged' || type === 'workPlanChanged') return ['clock', 'target'];
        if (type === 'baselineSet') return ['pin', ''];
        if (type === 'stageCompleted') return ['check', 'done'];
        if (type === 'checkChanged') return ['tasks', ''];
        if (type === 'stateChanged') return ['flag', ''];
        if (type === 'attachmentAdded' || type === 'attachmentRemoved') return ['clip', ''];
        if (type === 'cloned') return ['copy', ''];
        if (type === 'created' || type === 'stageAdded' || type === 'workAdded') return ['plus', ''];
        if (type === 'stageRemoved' || type === 'workRemoved') return ['trash', ''];
        if (type === 'linkChanged') return ['link', ''];
        return ['edit', ''];
    }

    // 활동 한 줄. id="a{활동 Id}" 로 딥링크(#a123 — 알림·변경 이력에서 들어옴)를 받는다.
    // 새 활동(서버가 표시 — 마지막으로 본 뒤 다른 사람이 남김)·고친 댓글·지운 댓글·알릴 사람·고치기 단추를 함께 그린다
    function feedItem(a) {
        var ic = feedIcon(a.type);
        var stage = a.stageId ? stageById(a.stageId) : null;
        var text = a.deleted
            ? '<div class="feed-text muted">' + icon('trash') + esc(a.text) + '</div>'
            : '<div class="feed-text">' + (a.type === 'comment' ? App.richText(a.text) : esc(a.text)) + '</div>';
        var mentions = (a.mentions || []).length
            ? '<div class="feed-mentions">' + a.mentions.map(function (m) { return '<span class="chip accent mention-chip">@' + esc(m.name) + '</span>'; }).join('') + '</div>'
            : '';
        var target = a.ref ? ' · <a href="#a' + a.ref + '" data-goto="' + a.ref + '">해당 댓글 보기</a>' : '';
        var edited = a.editedAt && !a.deleted ? ' · <span class="edited" title="' + esc(App.timeFull(a.editedAt)) + ' 에 수정">(수정됨)</span>' : '';
        var actions = a.canEdit
            ? '<span class="feed-actions no-print"><button type="button" class="btn small ghost" data-edit-comment="' + a.id + '">' + icon('edit') + '수정</button>' +
              '<button type="button" class="btn small ghost" data-delete-comment="' + a.id + '">' + icon('trash') + '삭제</button></span>'
            : '';
        return '<li id="a' + a.id + '"' + (newIds[a.id] ? ' class="new"' : '') + '><span class="feed-ic ' + ic[1] + '">' + icon(ic[0]) + '</span><div>' +
            text + mentions +
            (a.reason ? '<div class="feed-reason">' + esc(a.reason) + '</div>' : '') +
            '<div class="feed-meta">' + (newIds[a.id] ? '<span class="chip accent new-chip">새</span> ' : '') + esc(a.user) + ' · ' + App.timeTag(a.at) +
            (stage ? ' · ' + esc(stage.name) : '') + edited + target + actions + '</div></div></li>';
    }

    // 새 활동 표시는 상세를 연 때 서버가 정한다(a.new). 그 뒤의 변경 응답은 표시 없이 오므로 처음 본 표시를 기억해 둔다
    var newIds = {};
    function takeNew(list) {
        (list || []).forEach(function (a) { if (a.new) newIds[a.id] = true; });
    }
    takeNew(P.activities);

    // 활동은 서버가 최근 것만 싣는다(P.activities, 전체 건수 P.activityTotal). 나머지는 '더 보기'로 나눠 받는다.
    // 화면에 쌓인 목록(feedItems)은 최근부터 빈틈없이 이어진다 — 변경 응답이 새 최근 목록을 주면 합쳐서, 더 받아 둔 옛 활동을 잃지 않는다
    var feedItems = [];
    var feedEnd = false;          // 서버가 더 없다고 했다 (그 사이 다른 사람이 활동을 남겨 건수가 늘어도 다시 묻지 않게)
    var feedGen = 0;              // 목록을 버리고 다시 쌓을 때마다 올린다 — 그 전에 나간 '더 보기' 응답(옛 커서)을 버리려고
    function byRecent(a, b) {
        var d = Date.parse(b.at) - Date.parse(a.at);
        return d !== 0 ? d : b.id - a.id;
    }
    function mergeActivities(list) {
        var seen = {};
        feedItems = (list || []).concat(feedItems).filter(function (a) {
            if (seen[a.id]) return false;
            seen[a.id] = true;
            return true;
        }).sort(byRecent);
    }

    // 서버가 준 최근 목록을 받아 둔 목록에 합친다. 그 사이 다른 사람이 한 쪽보다 많이 남겼으면 두 목록이 겹치지 않아 가운데가 빈다 —
    // 그때는 이어지지 않는 옛 목록을 버리고 새 최근 목록부터 다시 쌓는다('더 보기'가 빈틈 없이 이어 받게)
    function mergeRecent(list) {
        list = list || [];
        if (feedItems.length && list.length && list.length < (P.activityTotal || 0)) {
            var known = {};
            feedItems.forEach(function (a) { known[a.id] = true; });
            if (!list.some(function (a) { return known[a.id]; })) {
                feedItems = [];
                feedEnd = false;
                feedGen++;
            }
        }
        mergeActivities(list);
    }

    // 활동 탭의 조건(종류·단계·검색). 조건이 있으면 그 조건으로 서버에서 따로 나눠 받아(filtered) 그리고, 없으면 쌓아 둔 최근 목록을 그린다
    var feedFilter = { kind: '', stageId: '', q: '' };
    var filtered = { items: [], end: false, gen: 0, stamp: null, loading: false };
    function filtering() { return !!(feedFilter.kind || feedFilter.stageId || feedFilter.q); }

    function renderFeed() {
        mergeRecent(P.activities);
        var total = Math.max(P.activityTotal || 0, feedItems.length);
        $('activity-count').textContent = total ? String(total) : '';
        var fresh = feedItems.filter(function (a) { return newIds[a.id]; }).length;
        $('activity-new').textContent = fresh ? '새 ' + fresh : '';
        renderStageFilter();
        if (filtering()) {
            // 조건을 건 동안 과제가 바뀌었으면(내 저장·새로 고침) 조건 목록도 다시 받는다
            if (filtered.stamp !== P.updatedAt && !filtered.loading) { loadFiltered(); return; }
            $('feed').innerHTML = filtered.items.length ? filtered.items.map(feedItem).join('')
                : '<li><span></span><p class="muted">' + (filtered.loading ? '불러오는 중…' : '활동 없음') + '</p></li>';
            $('feed-more').hidden = filtered.end || !filtered.items.length;
            $('feed-status').textContent = filtered.loading ? '' : '조건에 맞는 활동 ' + filtered.items.length + '건' + (filtered.end ? '' : ' 이상');
            return;
        }
        var html = '';
        var lastNew = -1;
        feedItems.forEach(function (a, i) { if (newIds[a.id]) lastNew = i; });
        feedItems.forEach(function (a, i) {
            html += feedItem(a);
            // 새 활동(위쪽)과 지난번에 본 활동 사이의 구분선 — 아래로 더 지난 기록이 있을 때만
            if (i === lastNew && i < feedItems.length - 1) {
                html += '<li class="feed-divider" role="separator"><span>' + icon('up') + '여기부터 위가 새 활동 (' + fresh + '건 · 지난번에 본 뒤)</span></li>';
            }
        });
        $('feed').innerHTML = html || '<li><span></span><p class="muted">활동 없음</p></li>';
        var more = !feedEnd && feedItems.length < total;
        $('feed-more').hidden = !more;
        $('feed-status').textContent = total > 0 ? (more ? '최근 ' + feedItems.length + '건 / 전체 ' + total + '건' : '전체 ' + total + '건') : '';
    }

    // 단계 고르기는 단계가 바뀌면(추가·삭제·이름) 다시 채운다. 고른 단계가 지워졌으면 '단계 전체'로
    function renderStageFilter() {
        var sel = $('feed-stage');
        var html = '<option value="">단계 전체</option>' + P.stages.map(function (s) {
            return '<option value="' + s.id + '">' + esc(s.name) + '</option>';
        }).join('');
        if (sel.dataset.html === html) return;
        sel.dataset.html = html;
        sel.innerHTML = html;
        if (feedFilter.stageId && !stageById(+feedFilter.stageId)) feedFilter.stageId = '';
        sel.value = feedFilter.stageId;
    }

    // 활동 한 쪽 받기 (beforeId 다음부터). workId 를 주면 그 작업의 활동만, filter 를 주면 그 조건으로
    function fetchActivities(beforeId, workId, filter, take) {
        var url = detailUrl('Activities') + '&id=' + P.id + (beforeId ? '&beforeId=' + beforeId : '') + (workId ? '&workId=' + workId : '') +
            (take ? '&take=' + take : '') + (seen.since ? '&since=' + encodeURIComponent(seen.since) : '');
        if (filter) {
            if (filter.kind) url += '&kind=' + encodeURIComponent(filter.kind);
            if (filter.stageId) url += '&stageId=' + encodeURIComponent(filter.stageId);
            if (filter.q) url += '&q=' + encodeURIComponent(filter.q);
        }
        return App.get(url).then(function (r) { takeNew(r.activities); return r; });
    }

    // 조건 목록을 처음부터 받는다. 조건을 바꾸는 사이 늦게 온 옛 응답은 세대(gen)로 버린다
    async function loadFiltered() {
        var gen = ++filtered.gen;
        filtered.loading = true;
        filtered.items = [];
        filtered.end = false;
        filtered.stamp = P.updatedAt;
        renderFeed();
        try {
            var r = await fetchActivities(null, null, feedFilter);
            if (gen !== filtered.gen) return;
            filtered.items = r.activities;
            filtered.end = !r.more;
        } catch (err) {
            if (gen !== filtered.gen) return;
            App.toast(err.message, 'error');
            filtered.end = true;
        }
        filtered.loading = false;
        renderFeed();
    }

    async function moreFeed() {
        var btn = $('feed-more');
        if (filtering()) {
            var lastF = filtered.items[filtered.items.length - 1];
            if (!lastF) return;
            var fgen = filtered.gen;
            await App.busy(btn, async function () {
                try {
                    var rf = await fetchActivities(lastF.id, null, feedFilter);
                    if (fgen !== filtered.gen) return;
                    var known = {};
                    filtered.items.forEach(function (a) { known[a.id] = true; });
                    filtered.items = filtered.items.concat(rf.activities.filter(function (a) { return !known[a.id]; }));
                    filtered.end = !rf.more;
                    renderFeed();
                } catch (err) { App.toast(err.message, 'error'); }
            });
            return;
        }
        var last = feedItems[feedItems.length - 1];
        if (!last) return;
        var gen = feedGen;
        await App.busy(btn, async function () {
            try {
                var r = await fetchActivities(last.id);
                // 요청하는 사이 목록이 새 최근 목록으로 다시 쌓였으면(mergeRecent) 이 쪽은 옛 목록의 뒤라 붙이면 가운데가 빈다 — 버린다.
                // 버튼은 그대로 보이므로 다시 누르면 새 목록의 끝부터 이어 받는다
                if (gen !== feedGen) return;
                mergeActivities(r.activities);
                if (!r.more) feedEnd = true;
                renderFeed();
            } catch (err) { App.toast(err.message, 'error'); }
        });
    }

    // #a123: 그 활동을 활동 탭에서 찾아 보여 준다. 받아 둔 목록에 없으면 더 오래된 쪽을 이어 받으며 찾는다(최대 1,000건).
    // 조건을 걸어 두었으면 풀고 찾는다(조건에 안 맞는 활동일 수 있다)
    async function goToActivity(id) {
        selectTab('activity', true);
        if (filtering()) clearFeedFilter();
        for (var i = 0; i < 5 && !feedItems.some(function (a) { return a.id === id; }) && !feedEnd && feedItems.length; i++) {
            var gen = feedGen;
            try {
                var r = await fetchActivities(feedItems[feedItems.length - 1].id, null, null, 200);
                if (gen !== feedGen) continue;
                mergeActivities(r.activities);
                if (!r.more) feedEnd = true;
            } catch (err) { App.toast(err.message, 'error'); break; }
        }
        renderFeed();
        var el = document.getElementById('a' + id);
        if (!el) { App.toast('활동을 찾지 못함', 'error'); return; }
        document.querySelectorAll('#feed > li.hit').forEach(function (x) { x.classList.remove('hit'); });
        el.classList.add('hit');
        el.setAttribute('tabindex', '-1');
        el.scrollIntoView({ block: 'center' });
        el.focus({ preventScroll: true });
    }

    function clearFeedFilter() {
        feedFilter = { kind: '', stageId: '', q: '' };
        filtered.gen++;
        filtered.items = [];
        filtered.stamp = null;
        document.querySelectorAll('#feed-filters [data-kind]').forEach(function (b) { b.setAttribute('aria-pressed', b.dataset.kind === '' ? 'true' : 'false'); });
        $('feed-stage').value = '';
        $('feed-q').value = '';
    }

    // ── 댓글 수정·지우기 (작성자만, 정해진 시간 안 — 단추는 서버가 정한 a.canEdit 일 때만 보인다) ──
    function activityById(id) {
        return feedItems.concat(filtered.items).filter(function (a) { return a.id === id; })[0] || null;
    }

    function openCommentEdit(a) {
        var picker = null;
        App.sheet({
            title: '댓글 수정',
            html: field('text', '내용', '<textarea name="text" rows="4" maxlength="' + LIM.text + '" required>' + esc(a.text) + '</textarea>') +
                '<div data-mentions data-field="mentions"></div>' +
                '<p class="hint">처음 남긴 글은 기록으로 남고, 목록에는 \'(수정됨)\'이 붙음. 새로 고른 사람에게만 알림</p>',
            primary: '저장',
            onOpen: function (form) {
                picker = Collab.mentions(form.querySelector('[data-mentions]'), form.elements.text, people, a.mentions || []);
            },
            onSubmit: async function (form) {
                await api('EditComment', { id: a.id, text: form.elements.text.value, mentions: picker ? picker.ids() : [] });
                App.toast('댓글 수정 완료');
            }
        });
    }

    async function deleteComment(a) {
        var ok = await App.confirm({ title: '댓글 삭제', message: '이 댓글의 내용을 삭제. 목록에는 \'삭제된 댓글\'로 자리만 남음', verb: '삭제' });
        if (!ok) return;
        try {
            await api('DeleteComment', { id: a.id });
            App.toast('댓글 삭제 완료');
        } catch (err) { App.toast(err.message, 'error'); }
    }

    function renderAll(keepScroll) {
        renderSummary();
        renderStepper();
        renderSchedule(keepScroll);
        renderInfo();
        renderFiles();
        renderFeed();
    }

    // ── 진행 내용에 이미지 넣기 ─────────────────────────────────────
    // 단추로 고르거나 클립보드에서 붙여 넣은(스크린샷) 이미지를 첨부로 올리고(Files?handler=Upload), 본문의 커서 자리에 '[이미지:첨부Id]'를 넣는다.
    // 화면(App.richText)이 그 자리에 그림을 그린다. 올린 파일은 자료 탭에도 보인다(단계가 있으면 그 단계의 자료)
    function bindImageInsert(textarea, button, stageId, onError) {
        if (!textarea || !button) return;
        var input = document.createElement('input');
        input.type = 'file';
        input.accept = '.png,.jpg,.jpeg,.gif,image/png,image/jpeg,image/gif';
        input.hidden = true;
        button.parentNode.insertBefore(input, button.nextSibling);

        function insertAt(token) {
            var start = textarea.selectionStart == null ? textarea.value.length : textarea.selectionStart;
            var end = textarea.selectionEnd == null ? start : textarea.selectionEnd;
            var before = textarea.value.slice(0, start);
            var after = textarea.value.slice(end);
            var glue = before.length && !/\s$/.test(before) ? ' ' : '';
            textarea.value = before + glue + token + (after.length && !/^\s/.test(after) ? ' ' : '') + after;
            var pos = (before + glue + token).length + 1;
            textarea.dispatchEvent(new Event('input', { bubbles: true }));
            textarea.focus();
            try { textarea.setSelectionRange(pos, pos); } catch (e) { /* 무시 */ }
        }

        async function upload(file) {
            if (!file) return;
            if (!/^image\/(png|jpeg|gif)$/.test(file.type)) { onError('PNG·JPG·GIF 만 가능'); return; }
            if (file.size > data.upload.maxBytes) { onError('이미지는 ' + data.upload.maxMB + 'MB 이하만 넣을 수 있음'); return; }
            var name = file.name && /\.(png|jpe?g|gif)$/i.test(file.name) ? file.name
                : '붙여넣기-' + App.today.replace(/-/g, '') + '-' + Date.now().toString(36) + (file.type === 'image/png' ? '.png' : file.type === 'image/gif' ? '.gif' : '.jpg');
            var form = new FormData();
            form.append('projectId', P.id);
            if (stageId) form.append('stageId', stageId);
            form.append('file', file, name);
            button.disabled = true;
            try {
                var r = await change(App.upload(App.url('/Projects/Files?handler=Upload') + compareQuery(), form));
                if (r.attachmentId) insertAt('[이미지:' + r.attachmentId + ']');
                App.toast('이미지 추가 완료');
            } catch (err) { onError(err.message); }
            finally { button.disabled = false; }
        }

        button.addEventListener('click', function () { input.click(); });
        input.addEventListener('change', function () {
            var file = input.files && input.files[0];
            input.value = '';
            upload(file);
        });
        textarea.addEventListener('paste', function (e) {
            var items = e.clipboardData && e.clipboardData.files;
            if (!items || !items.length) return;
            var file = Array.prototype.filter.call(items, function (f) { return /^image\//.test(f.type); })[0];
            if (!file) return;
            e.preventDefault();
            upload(file);
        });
    }

    // ── 시트 공통 ───────────────────────────────────────────────────
    function field(name, label, inner, optional) {
        return '<label class="field" data-field="' + name + '"><span class="label">' + label +
            (optional ? ' <span class="opt">선택</span>' : '') + '</span>' + inner + '</label>';
    }

    // 일정 변경 사유의 분류 고르기(선택). 분류가 하나도 없으면 칸을 그리지 않는다
    function reasonCodeHtml() {
        if (!REASONS.length) return '';
        return field('reasonCode', '사유 분류', '<select name="reasonCode"><option value="">고르지 않음</option>' +
            REASONS.map(function (r) { return '<option value="' + r.id + '">' + esc(r.name) + '</option>'; }).join('') + '</select>', true);
    }
    // 도움말의 그 절로 가는 '?' 링크. 시트에서 입력 중일 수 있어 새 탭으로 연다
    // 일정 변경 사유 칸: 계획 일정을 확정한 뒤에만 받는다(서버 Rules.NeedsChangeReason 과 같은 기준). 확정 전에는 칸을 그리지 않는다
    function needsReason() { return !!P.baselineAt; }
    function reasonFieldsHtml() {
        if (!needsReason()) return '<p class="hint" data-no-reason>계획 일정 확정 전: 사유 없이 변경</p>';
        return field('reason', '변경 사유' + helpQ('reason', '목표일 변경 사유'), '<textarea name="reason" rows="2" maxlength="' + LIM.reason + '" placeholder="사유" required></textarea>') +
            reasonCodeHtml();
    }

    function helpQ(id, label) {
        return '<a class="help-q" href="' + App.url('/Help#' + id) + '" target="_blank" rel="noopener" title="도움말: ' + label + '" aria-label="도움말: ' + label + '">' + icon('help') + '</a>';
    }
    function reasonCodeOf(form) {
        var el = form.elements.reasonCode;
        return el && el.value ? +el.value : null;
    }

    // 저장 전 미리보기(plan-preview.js) 주소
    function previewUrl(params) { return PlanPreview.url(params); }

    // 작업 시트의 선행 연결 → 미리보기 인자 ('id:유형:간격' 을 쉼표로, 없으면 '-')
    function linksParam(links) {
        return links.length ? links.map(function (l) { return l.predecessorId + ':' + l.type + ':' + l.lagDays; }).join(',') : '-';
    }

    // 이 작업으로 들어오는 선행 연결 (유형·간격 포함)
    function incomingLinks(workId) {
        return (P.links || []).filter(function (l) { return l.to === workId; });
    }

    function linkLabel(type, lag) {
        return LinkPicker.typeName(type) + (lag > 0 ? ' +' + lag + '근무일' : '');
    }

    // ── 시트: 단계 ──────────────────────────────────────────────────
    function checksHtml(s) {
        if (!s.checks.length) return '<li class="muted">항목 없음</li>';
        return s.checks.map(function (c) {
            return '<li data-check-row="' + c.id + '"><label class="check"><input type="checkbox" data-check="' + c.id + '"' + (c.done ? ' checked' : '') + ' />' +
                '<span>' + esc(c.text) + '</span></label>' +
                (c.done && c.doneBy ? '<span class="muted check-by">' + esc(c.doneBy) + '</span>' : '') +
                // 완료한 단계의 완료 조건은 문구를 고치거나 지울 수 없다(서버도 거절한다)
                (s.completedDate ? '' : '<button type="button" class="btn icon small ghost" data-edit-check="' + c.id + '" aria-label="항목 문구 수정" title="문구 수정">' + icon('edit') + '</button>' +
                    '<button type="button" class="btn icon small ghost" data-del-check="' + c.id + '" aria-label="항목 삭제">' + icon('x') + '</button>') + '</li>';
        }).join('');
    }

    // 목표일을 옮길 때 이후 단계의 미착수 작업도 같은 근무일만큼 옮길지 (건수는 서버가 센다, 기본 꺼짐)
    function cascadeWorksHtml(s) {
        if (!s || !s.laterWorks) return '';
        return '<label class="check"><input type="checkbox" name="cascadeWorks" />이후 미착수 작업 ' + s.laterWorks + '건도 이동</label>';
    }

    // ── 과제 간 단계 연결 (단계 시트 안) ──────────────────────────────
    // 다른 과제 단계와 잇는다. 자동으로 밀지 않고 어긋나면 두 과제에 경고만 보인다(서버가 판정 — CrossLinkView.Violated)
    function crossLinkText(x) {
        var date = x.stageDate ? (x.stageDone ? '완료 ' : '목표 ') + D.md(x.stageDate) : '날짜 미정';
        return (x.role === 'pred' ? '선행' : '후행') + ' · ' + x.projectTitle + ' · ' + x.stageName + ' (' + date + (x.lag ? ', 간격 ' + x.lag + '근무일' : '') + ')';
    }

    function crossViolationText(x) {
        if (!x.violated) return '';
        return x.role === 'pred'
            ? '선행 단계가 허용하는 날(' + D.md(x.earliest) + ')보다 이 단계 목표일이 앞섬'
            : '후행 단계 목표일이 이 단계가 허용하는 날(' + D.md(x.earliest) + ')보다 앞섬';
    }

    // 어긋난 연결은 노랑(위험) 칩 — 선행 쪽 과제처럼 자기 일정에는 문제가 없는 단계에도 붙으므로 지연(빨강)으로 보이지 않게 한다
    function crossChips(s) {
        return (s.crossLinks || []).map(function (x) {
            return '<a class="chip ' + (x.violated ? 'warn' : '') + '" href="' + App.url('/Projects/Detail?id=' + x.projectId) + '" title="' +
                esc(crossLinkText(x) + (x.violated ? ' · ' + crossViolationText(x) : '')) + '" data-cross-chip>' +
                icon(x.violated ? 'alert' : 'link') + esc((x.role === 'pred' ? '선행 ' : '후행 ') + x.projectTitle + ' · ' + x.stageName) + '</a>';
        }).join('');
    }

    function crossLinksSectionHtml() {
        return '<div class="sheet-section" data-cross><h3>다른 과제 연결 <span class="count" data-cross-count></span></h3>' +
            '<ul class="cross-list" data-cross-list></ul>' +
            '<div class="cross-add form" data-cross-add hidden>' +
            '<label class="field"><span class="label">방향</span><select data-cross-role>' +
            '<option value="pred">선행 (그 단계 후 이 단계)</option>' +
            '<option value="succ">후행 (이 단계 후 그 단계)</option></select></label>' +
            '<label class="field"><span class="label">과제 검색</span><input type="search" data-cross-q maxlength="100" placeholder="과제명 일부" autocomplete="off" /></label>' +
            '<label class="field" data-field="otherStageId"><span class="label">단계</span><select data-cross-stage></select></label>' +
            '<label class="field" data-field="lagDays"><span class="label">간격 (근무일)</span><input type="number" data-cross-lag min="0" max="250" step="1" value="0" inputmode="numeric" /></label>' +
            '<div class="inline-btns"><button type="button" class="btn small primary" data-cross-save>' + icon('link') + '연결</button>' +
            '<button type="button" class="btn small" data-cross-cancel>취소</button></div></div>' +
            '<div class="inline-btns" data-cross-open-row><button type="button" class="btn small" data-cross-open>' + icon('link') + '다른 과제 연결</button></div>' +
            '<span class="hint">일정은 자동으로 옮기지 않고 어긋나면 경고함</span></div>';
    }

    // 연결 목록·추가 칸. 입력에 name 을 두지 않는다 — 누르는 즉시 저장되므로 시트의 '작성 중인 내용' 확인 대상이 아니다
    function bindCrossLinks(form, sheet, sid) {
        var box = form.querySelector('[data-cross]');
        var list = box.querySelector('[data-cross-list]');
        var add = box.querySelector('[data-cross-add]');
        var q = box.querySelector('[data-cross-q]');
        var stageSel = box.querySelector('[data-cross-stage]');
        var timer = null, seq = 0;

        function refresh() {
            var cur = stageById(sid);
            var links = cur ? cur.crossLinks || [] : [];
            box.querySelector('[data-cross-count]').textContent = links.length ? String(links.length) : '';
            list.innerHTML = links.length ? links.map(function (x) {
                return '<li' + (x.violated ? ' class="bad"' : '') + '><span class="cross-main">' +
                    '<a href="' + App.url('/Projects/Detail?id=' + x.projectId) + '">' + esc(crossLinkText(x)) + '</a>' +
                    (x.violated ? '<span class="cross-bad">' + icon('alert') + esc(crossViolationText(x)) + '</span>' : '') + '</span>' +
                    '<button type="button" class="btn icon small ghost" data-cross-del="' + x.id + '" aria-label="연결 해제" title="연결 해제">' + icon('x') + '</button></li>';
            }).join('') : '<li class="muted">연결 없음</li>';
        }

        function search() {
            clearTimeout(timer);
            timer = setTimeout(function () {
                var my = ++seq;
                App.get(detailUrl('LinkTargets') + '&id=' + P.id + '&q=' + encodeURIComponent(q.value.trim())).then(function (r) {
                    if (my !== seq) return;
                    stageSel.innerHTML = r.projects.length ? r.projects.map(function (p) {
                        return '<optgroup label="' + esc(p.title) + '">' + p.stages.map(function (st) {
                            var d = st.completedDate ? '완료 ' + D.md(st.completedDate) : st.targetDate ? '목표 ' + D.md(st.targetDate) : '목표일 미정';
                            return '<option value="' + st.id + '">' + esc(p.title + ' · ' + st.name + ' (' + d + ')') + '</option>';
                        }).join('') + '</optgroup>';
                    }).join('') : '<option value="">과제 없음</option>';
                }, function (err) { sheet.setError(err.message); });
            }, 300);
        }

        box.querySelector('[data-cross-open]').addEventListener('click', function () {
            add.hidden = false;
            box.querySelector('[data-cross-open-row]').hidden = true;
            search();
            q.focus();
        });
        box.querySelector('[data-cross-cancel]').addEventListener('click', function () {
            add.hidden = true;
            box.querySelector('[data-cross-open-row]').hidden = false;
            sheet.setError(null);
        });
        q.addEventListener('input', search);
        // 검색 칸에서 Enter 는 시트 저장이 아니라 검색이다
        q.addEventListener('keydown', function (e) { if (e.key === 'Enter') { e.preventDefault(); search(); } });
        box.querySelector('[data-cross-save]').addEventListener('click', function (e) {
            var btn = e.currentTarget;
            App.busy(btn, async function () {
                try {
                    await api('AddStageLink', {
                        stageId: sid, otherStageId: +stageSel.value || 0, role: box.querySelector('[data-cross-role]').value,
                        lagDays: parseInt(box.querySelector('[data-cross-lag]').value, 10) || 0
                    });
                    sheet.setError(null);
                    add.hidden = true;
                    box.querySelector('[data-cross-open-row]').hidden = false;
                    App.toast('연결 완료');
                } catch (err) { sheet.setError(err.message, err.field); }
                refresh();
            });
        });
        list.addEventListener('click', function (e) {
            var del = e.target.closest('[data-cross-del]');
            if (!del) return;
            App.busy(del, async function () {
                try {
                    await api('RemoveStageLink', { id: +del.dataset.crossDel, projectId: P.id });
                    sheet.setError(null);
                    App.toast('연결 해제 완료');
                } catch (err) { sheet.setError(err.message, err.field); }
                refresh();
            });
        });
        refresh();
    }

    // tab: 처음 보일 칸(간트 막대를 눌렀을 때 — 'plan'·'progress'). 없으면 마지막으로 본 칸
    function openStageSheet(s, tab) {
        var isNew = !s;
        var index = isNew ? -1 : P.stages.indexOf(s);
        var later = isNew ? 0 : P.stages.filter(function (x) { return x.sort > s.sort && !x.completedDate && x.targetDate; }).length;
        var version = isNew ? null : s.version;
        var sid = isNew ? null : s.id;
        var refreshUi = function () {};      // onOpen 이 채운다 (충돌 뒤 사유 칸 표시 등을 최신 값 기준으로 다시 맞춤)

        // 시트는 세 칸으로 나눈다: 정보(이름·작업 추가·순서) · 일정(목표일·방식·연결) · 진행(체크리스트·완료일). 새 단계는 정보·일정만
        var infoPane = field('name', '단계명', '<input name="name" maxlength="' + LIM.stageName + '" required value="' + esc(isNew ? '' : s.name) + '" />');
        var planPane = '';
        var progressPane = '';
        if (!isNew && s.forecastOver > 0) {
            planPane += '<p class="form-warn">' + icon('clock') + '<span>작업 기준 예상 종료 ' + s.forecast + ' (+' + s.forecastOver + '일)</span></p>';
        }
        planPane += field('targetDate', '목표일', '<input type="date" name="targetDate" value="' + (isNew ? '' : s.targetDate || '') + '" />', true) +
            '<span class="hint" data-target-hint></span>';
        // 선후 관계·목표일 정하는 방식(규칙 23·규칙 1 의 예외). 첫 단계에는 '앞 단계'가 없어 동시 진행을 고를 수 없다.
        // 목표일은 기본으로 작업 일정에 맞춘다(새 단계는 켠 채로 시작)
        var canParallel = isNew ? P.stages.length > 0 : index > 0;
        planPane += '<div class="field stage-flags" data-field="flags">' +
            (canParallel ? '<label class="check"><input type="checkbox" name="parallel"' + (!isNew && s.parallel ? ' checked' : '') + ' />앞 단계와 동시' + helpQ('parallel', '동시 진행 단계') + '</label>' : '') +
            '<label class="check"><input type="checkbox" name="autoTarget"' + (isNew || s.autoTarget ? ' checked' : '') + ' />작업 일정에 맞춤' + helpQ('parallel', '작업 일정에 맞춘 목표일') + '</label>' +
            '<span class="hint" data-auto-hint hidden></span></div>';
        if (!isNew && s.inboundHint && s.inboundHint !== s.targetDate) {
            planPane += '<div class="form-note"><span>추천 입고일 <b>' + s.inboundHint + '</b></span>' +
                '<span class="muted">검수일 + 해상 ' + P.oceanLeadDays + '일</span>' +
                '<button type="button" class="btn small" data-apply-hint>적용</button></div>';
        }
        if (isNew) planPane += '<div data-target-preview></div>';
        if (!isNew) {
            planPane += '<div data-reason hidden class="form">' +
                field('reason', '변경 사유' + helpQ('reason', '목표일 변경 사유'), '<textarea name="reason" rows="2" maxlength="' + LIM.reason + '" placeholder="사유"></textarea>') +
                reasonCodeHtml() +
                (later > 0 ? '<label class="check"><input type="checkbox" name="cascade" />이후 ' + later + '개 단계도 이동' + helpQ('cascade', '연쇄 이동') + '</label>' : '') +
                cascadeWorksHtml(s) +
                '</div>';
            // 저장 전 미리보기: 목표일을 바꾸면 함께 옮겨지는 단계·작업과 예상 종료 전/후 (서버 계산)
            planPane += '<div data-target-preview></div>';
            planPane += crossLinksSectionHtml();
            progressPane += '<div class="sheet-section first" data-field="check"><h3>체크리스트 <span class="count" data-check-count></span></h3>' +
                '<ul class="check-list" data-checks></ul>' +
                '<div class="add-inline"><input data-new-check maxlength="' + LIM.checkText + '" placeholder="항목 추가" aria-label="체크 항목" />' +
                '<button type="button" class="btn small" data-add-check>' + icon('plus') + '추가</button></div></div>';
            progressPane += '<div class="field" data-field="completedDate"><span class="label">완료일</span>' +
                '<input type="date" name="completedDate" value="' + (s.completedDate || '') + '" />' +
                '<div class="inline-btns"><button type="button" class="btn small" data-done-today>' + icon('check') + '오늘 완료</button>' +
                '<button type="button" class="btn small" data-clear-done>완료 취소</button></div></div>' +
                '<p class="form-warn" data-future hidden>' + icon('alert') + '<span>완료일이 미래</span></p>' +
                (!s.completedDate && s.openWorks > 0
                    ? '<label class="check" data-close-works hidden><input type="checkbox" name="closeWorks" />' +
                      '남은 작업 ' + s.openWorks + '건도 완료 처리</label>'
                    : '');
            // Excel 에서 복사한 작업 목록을 이 단계에 한 번에 넣는다
            infoPane += '<div class="field"><span class="label">작업</span><div class="inline-btns">' +
                '<button type="button" class="btn small" data-stage-add-works>' + icon('tasks') + '여러 개 추가</button></div></div>';
        }
        var html = isNew ? '<div class="form">' + infoPane + planPane + '</div>'
            : '<div data-pane="info">' + infoPane + '</div><div data-pane="plan">' + planPane + '</div><div data-pane="progress">' + progressPane + '</div>';

        function stageConflict(form, sheet) {
            var cur = stageById(sid);
            if (!cur) return '다른 사용자가 단계를 삭제함';
            sheet.clearConflictNotes();
            var f = form.elements;
            mergeField(sheet, f.name, 'name', s.name, cur.name);
            mergeField(sheet, f.targetDate, 'targetDate', s.targetDate, cur.targetDate, cur.targetDate || '미정');
            mergeField(sheet, f.completedDate, 'completedDate', s.completedDate, cur.completedDate, cur.completedDate ? '완료 ' + cur.completedDate : '완료 취소');
            s = cur;
            version = cur.version;
            refreshUi();
            return CONFLICT;
        }
        // 저장 단추 밖의 동작(삭제·순서·체크리스트)이 409 면 저장과 같이 최신 버전으로 맞추고 알린다
        function stageFail(sheet, err) {
            var message = err.message;
            if (err.status === 409) message = stageConflict(sheet.form, sheet) || message;
            sheet.setError(message, err.field);
        }
        // 체크리스트를 바꾸면 단계 버전이 오른다. 이 시트가 저장하는 칸(이름·목표일·완료일)이 그대로면 새 버전을 받아들인다 —
        // 그러지 않으면 내가 체크한 뒤 단계를 저장할 때 스스로 충돌한다. 그 칸을 다른 사람이 바꿨으면 그대로 두어 저장할 때 맞춘다
        function adoptVersion() {
            var cur = stageById(sid);
            if (cur && cur.name === s.name && cur.targetDate === s.targetDate && cur.completedDate === s.completedDate) {
                s = cur;
                version = cur.version;
            }
        }

        App.sheet({
            title: isNew ? '단계 추가' : '단계 · ' + s.name,
            html: html,
            // 새 단계는 이름과 일정뿐이라 칸을 나누지 않고 한 화면에 보인다
            tabs: isNew ? null
                : [{ key: 'info', label: '정보' }, { key: 'plan', label: '일정' }, { key: 'progress', label: '진행' }],
            tab: isNew ? null : 'info',
            forceTab: isNew ? null : tab,
            tabKey: isNew ? null : 'sheet.tab.stage',
            primary: isNew ? '추가' : '저장',
            draftKey: 'stage.' + (isNew ? 'new.' + P.id : sid),
            // 다른 사용자가 먼저 고쳤으면: 최신 버전으로 바꾸고, 그 사람이 바꾼 값을 항목 옆에 보인다. 입력한 값은 그대로 둔다
            onConflict: isNew ? null : stageConflict,
            danger: isNew ? null : {
                label: '단계 삭제',
                onClick: async function (sheet) {
                    var ok = await App.confirm({
                        title: '단계 삭제',
                        message: '"' + s.name + '" 단계' + (s.works.length ? '와 작업 ' + s.works.length + '건' : '') + ' 삭제 (되돌릴 수 없음)',
                        verb: '단계 삭제'
                    });
                    if (!ok) return;
                    try {
                        // 시트를 연 뒤 다른 사람이 바꾼 단계(작업이 늘었을 수 있다)를 모르고 지우지 않게 본 버전을 함께 보낸다
                        await api('DeleteStage', { id: sid, version: version });
                        sheet.close();
                        App.toast('단계 삭제 완료');
                    } catch (err) { stageFail(sheet, err); }
                }
            },
            onOpen: function (form, sheet) {
                var target = form.elements.targetDate;
                var reasonBox = form.querySelector('[data-reason]');
                var done = form.elements.completedDate;
                var future = form.querySelector('[data-future]');
                var hint = form.querySelector('[data-target-hint]');
                var f = form.elements;
                // 목표일을 바꾸면(이미 정한 목표일) 연쇄 이동·작업 포함까지 반영한 미리보기, 처음 정하거나 그대로면 휴일 안내만
                var preview = PlanPreview.attach(form.querySelector('[data-target-preview]'), {
                    url: function () {
                        var v = target.value;
                        if (!isNew && s.targetDate && v !== s.targetDate) {
                            return previewUrl({
                                kind: 'stage', id: sid, date: v || null,
                                cascade: f.cascade && f.cascade.checked ? 'true' : null,
                                works: f.cascadeWorks && f.cascadeWorks.checked ? 'true' : null
                            });
                        }
                        return v ? previewUrl({ kind: 'day', date: v }) : null;
                    },
                    noMoves: '다른 일정은 그대로'
                });

                var autoBox = f.autoTarget;
                var autoHint = form.querySelector('[data-auto-hint]');
                // 작업이 있는 단계에서 작업 일정에 맞추면 목표일 칸은 잠기고(서버가 정한다) 사유도 받지 않는다.
                // 작업이 없으면 맞출 일정이 없어 목표일을 직접 정한다(작업을 추가하면 그 일정으로 맞춘다)
                var nWorks = isNew ? 0 : s.works.length;
                function onAuto() {
                    var on = autoBox.checked;
                    var lock = on && nWorks > 0;
                    target.disabled = lock;
                    autoHint.hidden = !on;
                    if (lock) {
                        target.value = s.worksTo || target.value;
                        autoHint.textContent = '작업 ' + nWorks + '개 중 가장 늦은 종료 ' + (s.worksTo || '');
                    } else if (on) {
                        autoHint.textContent = '작업 추가 시 자동 맞춤';
                    } else if (!isNew) {
                        target.value = s.targetDate || '';
                    }
                }
                function onTarget() {
                    var notes = '';
                    if (!isNew && s.baselineDate) {
                        var slip = target.value ? D.diff(target.value, s.baselineDate) : null;
                        notes += '계획 일정 ' + s.baselineDate + (slip == null ? '' : slip === 0 ? ' (그대로)' : ' (' + signed(slip) + '일)');
                    }
                    hint.textContent = notes;
                    if (reasonBox) reasonBox.hidden = !needsReason() || (autoBox.checked && nWorks > 0) || !(s.targetDate && target.value !== s.targetDate);
                    preview.update();
                }
                autoBox.addEventListener('change', function () { onAuto(); onTarget(); });
                onAuto();
                var closeWorks = form.querySelector('[data-close-works]');
                function onDone() {
                    if (future) future.hidden = !(done.value && done.value > userToday());
                    // 미완료 단계를 완료할 때만 남은 작업을 함께 닫을지 묻는다
                    if (closeWorks) {
                        closeWorks.hidden = !done.value;
                        if (!done.value) form.elements.closeWorks.checked = false;
                    }
                }

                target.addEventListener('input', onTarget);
                ['cascade', 'cascadeWorks'].forEach(function (n) { if (f[n]) f[n].addEventListener('change', function () { preview.update(); }); });
                onTarget();
                if (!isNew) bindCrossLinks(form, sheet, sid);
                if (done) { done.addEventListener('input', onDone); onDone(); }
                refreshUi = function () { onTarget(); if (done) onDone(); };

                var hintBtn = form.querySelector('[data-apply-hint]');
                if (hintBtn) hintBtn.addEventListener('click', function () { target.value = s.inboundHint; onTarget(); });
                var todayBtn = form.querySelector('[data-done-today]');
                // '오늘'은 접속한 PC 의 날짜 (해외 법인에서도 그 나라 날짜로 기록, App.userToday)
                if (todayBtn) todayBtn.addEventListener('click', function () { done.value = userToday(); onDone(); });
                var clearBtn = form.querySelector('[data-clear-done]');
                if (clearBtn) clearBtn.addEventListener('click', function () { done.value = ''; onDone(); });

                var addWorks = form.querySelector('[data-stage-add-works]');
                // 단계 시트는 저장하지 않은 입력이 없을 때만 닫고 붙여넣기 시트로 넘어간다(입력이 있으면 먼저 저장하거나 버리게)
                if (addWorks) addWorks.addEventListener('click', function () {
                    if (sheet.isDirty()) { sheet.setError('저장하지 않은 입력이 있음'); return; }
                    sheet.close();
                    openWorksPaste(stageById(sid));
                });

                // 체크리스트: 누르는 즉시 저장하고 목록만 다시 그린다
                var checksEl = form.querySelector('[data-checks]');
                if (checksEl) {
                    var refresh = function () {
                        var cur = stageById(sid);
                        if (!cur) return;
                        checksEl.innerHTML = checksHtml(cur);
                        form.querySelector('[data-check-count]').textContent = cur.checkTotal ? cur.checkDone + '/' + cur.checkTotal : '';
                    };
                    // 체크리스트 변경은 단계 버전을 확인·증가시키므로 한 번에 하나씩 차례로 보낸다(빠르게 여러 개 눌러도
                    // 앞 응답의 새 버전으로 다음을 보낸다). 버전은 보낼 때 화면이 아는 최신 단계 버전
                    var queue = Promise.resolve();
                    var run = function (handler, body) {
                        var next = queue.then(async function () {
                            var cur = stageById(sid);
                            body.version = cur ? cur.version : version;
                            try {
                                await api(handler, body);
                                sheet.setError(null);
                                adoptVersion();
                                return true;
                            } catch (err) {
                                if (err.status === 409) adoptVersion();
                                sheet.setError(err.message, err.field);
                                return false;
                            } finally { refresh(); }
                        });
                        queue = next.catch(function () { });
                        return next;
                    };
                    refresh();
                    checksEl.addEventListener('change', function (e) {
                        var box = e.target.closest('[data-check]');
                        if (box) run('ToggleCheck', { id: +box.dataset.check, done: box.checked });
                    });
                    checksEl.addEventListener('click', function (e) {
                        var del = e.target.closest('[data-del-check]');
                        if (del) { run('DeleteCheck', { id: +del.dataset.delCheck }); return; }
                        var edit = e.target.closest('[data-edit-check]');
                        if (edit) editCheck(+edit.dataset.editCheck);
                    });
                    // 문구 수정: 그 줄을 입력칸으로 바꾸고 Enter·저장으로 보낸다(Esc·취소는 되돌림). 서버가 '옛 → 새' 이력을 남긴다
                    var editCheck = function (id) {
                        var row = checksEl.querySelector('[data-check-row="' + id + '"]');
                        var cur = stageById(sid);
                        var item = cur && cur.checks.filter(function (c) { return c.id === id; })[0];
                        if (!row || !item) return;
                        row.innerHTML = '<input data-edit-text maxlength="' + LIM.checkText + '" aria-label="체크 항목 문구" value="' + esc(item.text) + '" />' +
                            '<button type="button" class="btn small" data-edit-save>저장</button>' +
                            '<button type="button" class="btn small ghost" data-edit-cancel>취소</button>';
                        var box = row.querySelector('[data-edit-text]');
                        box.focus();
                        var save = function () {
                            if (!box.value.trim() || box.value.trim() === item.text) { refresh(); return; }
                            run('SaveCheck', { stageId: sid, id: id, text: box.value });
                        };
                        row.querySelector('[data-edit-save]').addEventListener('click', save);
                        row.querySelector('[data-edit-cancel]').addEventListener('click', function () { refresh(); });
                        box.addEventListener('keydown', function (e) {
                            if (e.key === 'Enter') { e.preventDefault(); save(); }
                            else if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); refresh(); }
                        });
                    };
                    var input = form.querySelector('[data-new-check]');
                    var add = function () {
                        if (!input.value.trim()) return;
                        run('SaveCheck', { stageId: sid, id: null, text: input.value }).then(function (ok) { if (ok) input.value = ''; input.focus(); });
                    };
                    form.querySelector('[data-add-check]').addEventListener('click', add);
                    input.addEventListener('keydown', function (e) {
                        if (e.key === 'Enter') { e.preventDefault(); add(); }
                    });
                }
            },
            onSubmit: async function (form) {
                var f = form.elements;
                await api('SaveStage', {
                    projectId: P.id,
                    id: sid,
                    name: f.name.value,
                    targetDate: f.targetDate.value || null,
                    completedDate: isNew ? null : (f.completedDate.value || null),
                    reason: f.reason ? f.reason.value : null,
                    reasonCode: f.reason && f.reason.value ? reasonCodeOf(form) : null,
                    cascade: f.cascade ? f.cascade.checked : false,
                    cascadeWorks: f.cascadeWorks ? f.cascadeWorks.checked : false,
                    closeWorks: f.closeWorks ? f.closeWorks.checked : false,
                    parallel: f.parallel ? f.parallel.checked : false,
                    autoTarget: f.autoTarget.checked,
                    version: version
                });
                App.toast(isNew ? '단계 추가 완료' : '단계 저장 완료');
            }
        });
    }

    // 간트에서 단계 목표 막대의 끝을 끌었을 때: 끈 날짜(고칠 수 있음)·연쇄 이동 선택으로 무엇이 옮겨지는지 미리 보이고,
    // 사유를 받아 저장한다. 취소하면 원래대로 되돌린다
    function openTargetChange(s, newDate) {
        if (!s || newDate === s.targetDate) { renderSchedule(true); return; }
        var later = P.stages.filter(function (x) { return x.sort > s.sort && !x.completedDate && x.targetDate; }).length;
        var preview = null;
        App.sheet({
            title: '목표일 변경 · ' + s.name,
            draftKey: 'target.' + s.id,
            onConflict: function (form, sheet) {
                var cur = stageById(s.id);
                if (!cur) return '다른 사용자가 단계를 삭제함';
                sheet.clearConflictNotes();
                var changed = [];
                if (cur.targetDate !== s.targetDate) changed.push('목표일 ' + (cur.targetDate || '미정'));
                if (cur.name !== s.name) changed.push('단계명 ' + cur.name);
                if (cur.completedDate !== s.completedDate) changed.push(cur.completedDate ? '완료 ' + cur.completedDate : '완료 취소');
                if (changed.length) sheet.conflictNote(null, changed.join(' · '));
                s = cur;
                if (preview) preview.now();
                return CONFLICT;
            },
            html: '<div class="form-note" data-target-note></div>' +
                field('targetDate', '바꿀 목표일', '<input type="date" name="targetDate" required value="' + newDate + '" />') +
                reasonFieldsHtml() +
                (later > 0 ? '<label class="check"><input type="checkbox" name="cascade" />이후 ' + later + '개도 이동' + helpQ('cascade', '연쇄 이동') + '</label>' : '') +
                cascadeWorksHtml(s) +
                '<div data-target-preview></div>',
            primary: '변경',
            onOpen: function (form) {
                var f = form.elements;
                var note = form.querySelector('[data-target-note]');
                preview = PlanPreview.attach(form.querySelector('[data-target-preview]'), {
                    url: function () {
                        return previewUrl({
                            kind: 'stage', id: s.id, date: f.targetDate.value || null,
                            cascade: f.cascade && f.cascade.checked ? 'true' : null,
                            works: f.cascadeWorks && f.cascadeWorks.checked ? 'true' : null
                        });
                    },
                    noMoves: '다른 일정은 그대로',
                    onResult: function (r) {
                        var shift = r && r.shift != null ? '근무일 ' + signed(r.shift) + '일' : '';
                        note.innerHTML = '<b>' + (s.targetDate || '미정') + ' → ' + (f.targetDate.value || '미정') + '</b>' + (shift ? '<span class="muted">' + shift + '</span>' : '');
                    }
                });
                note.innerHTML = '<b>' + (s.targetDate || '미정') + ' → ' + newDate + '</b>';
                f.targetDate.addEventListener('input', function () { preview.update(); });
                ['cascade', 'cascadeWorks'].forEach(function (n) { if (f[n]) f[n].addEventListener('change', function () { preview.update(); }); });
                preview.now();
                if (f.reason) f.reason.focus();
            },
            onClose: function (saved) { if (preview) preview.stop(); if (!saved) renderSchedule(true); },
            onSubmit: async function (form) {
                var f = form.elements;
                await api('SaveStage', {
                    projectId: P.id, id: s.id, name: s.name, targetDate: f.targetDate.value || null, completedDate: s.completedDate,
                    reason: f.reason ? f.reason.value : null, reasonCode: f.reason ? reasonCodeOf(form) : null, cascade: f.cascade ? f.cascade.checked : false,
                    cascadeWorks: f.cascadeWorks ? f.cascadeWorks.checked : false, version: s.version
                });
                App.toast('목표일 변경 완료');
            }
        });
    }

    // ── 시트: 작업 ──────────────────────────────────────────────────
    function workPayload(w, changes) {
        var body = {
            id: w.id, stageId: w.stageId, title: w.title, owner: w.owner || '', coOwner: w.coOwner || '',
            planStart: w.planStart, planEnd: w.planEnd, actualStart: w.actualStart, actualEnd: w.actualEnd,
            progress: w.progress, note: w.note || '', reason: null, version: w.version, predecessors: null,
            clientToday: App.localToday()
        };
        Object.keys(changes).forEach(function (k) { body[k] = changes[k]; });
        return body;
    }

    // 간트에서 작업 목표 막대를 끌었을 때: 끈 일정(고칠 수 있음)으로 함께 밀리는 작업·단계 예상 종료를 미리 보이고 사유를 받아 저장한다
    function openPlanChange(w, from, to) {
        if (!w || (from === w.planStart && to === w.planEnd)) { renderSchedule(true); return; }
        var preview = null;
        App.sheet({
            title: '목표 일정 변경 · ' + w.title,
            draftKey: 'plan.' + w.id,
            onConflict: function (form, sheet) {
                var cur = workById(w.id);
                if (!cur) return '다른 사용자가 작업을 삭제함';
                sheet.clearConflictNotes();
                if (cur.planStart !== w.planStart || cur.planEnd !== w.planEnd) sheet.conflictNote(null, '목표 일정 ' + cur.planStart + ' ~ ' + cur.planEnd);
                w = cur;      // 끌어 온 날짜 말고는 최신 값으로 저장한다
                if (preview) preview.now();
                return CONFLICT;
            },
            html: '<div class="form-note" data-plan-note></div>' +
                '<div class="field-row">' +
                field('planStart', '목표 시작', '<input type="date" name="planStart" data-range-start="plan" required value="' + from + '" />') +
                field('planEnd', '목표 종료', '<input type="date" name="planEnd" data-range-end="plan" required value="' + to + '" />') +
                '</div>' +
                reasonFieldsHtml() +
                '<div data-plan-preview></div>',
            primary: '변경',
            onOpen: function (form) {
                var f = form.elements;
                var note = form.querySelector('[data-plan-note]');
                function head(days) {
                    note.innerHTML = '<b>' + D.md(w.planStart) + ' ~ ' + D.md(w.planEnd) + ' → ' + D.md(f.planStart.value) + ' ~ ' + D.md(f.planEnd.value) + '</b>' +
                        '<span class="muted">근무일 ' + w.planWorkDays + '일' + (days != null ? ' → ' + days + '일' : '') + '</span>';
                }
                preview = PlanPreview.attach(form.querySelector('[data-plan-preview]'), {
                    url: function () {
                        if (!f.planStart.value || !f.planEnd.value) return null;
                        return previewUrl({ kind: 'work', id: w.id, from: f.planStart.value, to: f.planEnd.value });
                    },
                    noMoves: '함께 옮길 작업 없음',
                    onResult: function (r) { head(r ? r.workDays : null); }
                });
                head(null);
                ['planStart', 'planEnd'].forEach(function (n) { f[n].addEventListener('input', function () { preview.update(); }); });
                preview.now();
                if (f.reason) f.reason.focus();
            },
            onClose: function (saved) { if (preview) preview.stop(); if (!saved) renderSchedule(true); },
            onSubmit: async function (form) {
                var f = form.elements;
                await api('SaveWork', workPayload(w, { planStart: f.planStart.value || null, planEnd: f.planEnd.value || null,
                    reason: f.reason ? f.reason.value : null, reasonCode: f.reason ? reasonCodeOf(form) : null }));
                App.toast('목표 일정 변경 완료');
            }
        });
    }

    function savedLinks(workId) {
        return incomingLinks(workId).map(function (l) { return { predecessorId: l.from, type: l.type || 'fs', lagDays: l.lag || 0 }; });
    }
    // 선행에 맞춰 옮겨진 일정 안내 (서버 미리보기의 fit)
    function fitText(from, to, fit) {
        return '선행에 맞춰 ' + D.md(from) + '~' + D.md(to) + ' → <b>' + D.md(fit.start) + '~' + D.md(fit.end) + '</b> 이동';
    }

    // 간트에서 점을 끌어 놓았을 때·의존선을 눌렀을 때: 두 작업의 연결 하나를 정한다(유형·간격·해제).
    // 뒤 작업이 선행과 겹치면 서버가 기간을 지킨 채 뒤로 옮긴 일정을 보이고, 그 일정으로 함께 저장한다
    function openLinkSheet(fromId, toId) {
        var a = workById(fromId), w = workById(toId);
        if (!a || !w) return;
        var preview = null;
        function current() { return savedLinks(toId).filter(function (l) { return l.predecessorId === fromId; })[0]; }
        var link = current();
        function linksWith(form) {
            var f = form.elements, mine = { predecessorId: fromId, type: f.linkType.value, lagDays: LinkPicker.lagOf(f.linkLag.value) };
            var had = false;
            var list = savedLinks(toId).map(function (l) { if (l.predecessorId !== fromId) return l; had = true; return mine; });
            return had ? list : list.concat([mine]);
        }
        App.sheet({
            title: link ? '선행 연결 수정' : '선행 연결',
            draftKey: 'link.' + fromId + '.' + toId,
            onConflict: function (form, sheet) {
                var cur = workById(toId);
                if (!cur || !workById(fromId)) return '다른 사용자가 작업을 삭제함';
                sheet.clearConflictNotes();
                if (cur.planStart !== w.planStart || cur.planEnd !== w.planEnd) sheet.conflictNote(null, '목표 일정 ' + cur.planStart + ' ~ ' + cur.planEnd);
                w = cur;
                preview.now();
                return CONFLICT;
            },
            html: '<div class="link-pair" data-link-pair><span>' + esc(a.title) + '</span>' + icon('right') + '<span>' + esc(w.title) + '</span></div>' +
                '<div class="field-row">' +
                field('linkType', '유형' + helpQ('links', '의존 관계: 유형과 간격'), '<select name="linkType">' + LinkPicker.typeOptions(link ? link.type : 'fs') + '</select>') +
                field('linkLag', '간격(근무일)', '<input type="number" name="linkLag" min="0" max="' + LinkPicker.MAX_LAG + '" step="1" inputmode="numeric" value="' + (link ? link.lagDays : 0) + '" />') +
                '</div>' +
                '<div class="form-note" data-fit-note></div>' +
                (needsReason() ? '<div data-reason hidden>' + reasonFieldsHtml() + '</div>' : '') +
                '<div data-link-preview></div>',
            primary: link ? '저장' : '연결',
            danger: !link ? null : {
                label: '연결 해제',
                onClick: async function (sheet) {
                    try {
                        await api('SaveWork', workPayload(w, { links: savedLinks(toId).filter(function (l) { return l.predecessorId !== fromId; }) }));
                        sheet.close();
                        App.toast('선행 연결 해제 완료');
                    } catch (err) {
                        if (err.status === 409) w = workById(toId) || w;
                        sheet.setError(err.message, err.field);
                    }
                }
            },
            onOpen: function (form) {
                var f = form.elements, note = form.querySelector('[data-fit-note]'), reason = form.querySelector('[data-reason]');
                preview = PlanPreview.attach(form.querySelector('[data-link-preview]'), {
                    url: function () { return previewUrl({ kind: 'work', id: toId, from: w.planStart, to: w.planEnd, links: linksParam(linksWith(form)), fit: 'true' }); },
                    onResult: function (r) {
                        var fit = r && r.fit;
                        note.innerHTML = '<span>' + (fit && fit.moved ? fitText(w.planStart, w.planEnd, fit) : esc(w.title) + ' 일정 그대로: ' + D.md(w.planStart) + '~' + D.md(w.planEnd)) + '</span>';
                        if (reason) reason.hidden = !(fit && fit.moved);
                    }
                });
                note.innerHTML = '<span>' + esc(w.title) + ' ' + D.md(w.planStart) + '~' + D.md(w.planEnd) + '</span>';
                f.linkType.addEventListener('change', function () { preview.now(); });
                f.linkLag.addEventListener('input', function () { preview.update(); });
                preview.now();
            },
            onClose: function () { if (preview) preview.stop(); },
            onSubmit: async function (form) {
                var f = form.elements;
                await preview.settled();
                var r = preview.result(), fit = r && r.fit;
                await api('SaveWork', workPayload(w, { links: linksWith(form), planStart: fit ? fit.start : w.planStart, planEnd: fit ? fit.end : w.planEnd,
                    reason: fit && fit.moved && f.reason ? f.reason.value : null, reasonCode: fit && fit.moved && f.reason ? reasonCodeOf(form) : null }));
                if (!showLinks) $('show-links').click();      // 방금 이은 선이 보이게
                App.toast(link ? '선행 연결 저장 완료' : '선행 연결 완료');
            }
        });
    }

    // ── 시트: 오늘 기준 재계획 ──────────────────────────────────────
    // 예측(오늘·실적·의존 관계로 전파)과 목표가 다른 미착수 작업을 예측대로 옮긴다. 옮겨질 작업을 서버가 계산해 보이고,
    // 사유 한 번으로 저장한다(작업마다 이력 1건, 같은 묶음). 그사이 일정이 바뀌면(409) 다시 계산해 보인다
    function openReplanSheet() {
        var preview = null;
        App.sheet({
            title: '재계획',
            wide: true,
            draftKey: 'replan.' + P.id,
            html: '<p class="hint">예측이 목표보다 늦은 미착수 작업을 예측대로 옮김. ' +
                '진행 중·완료 작업은 그대로</p>' +
                '<div data-replan-preview></div>' +
                field('reason', '재계획 사유', '<textarea name="reason" rows="2" maxlength="' + LIM.reason + '" placeholder="사유" required></textarea>') +
                reasonCodeHtml(),
            primary: '재계획',
            onOpen: function (form) {
                preview = PlanPreview.attach(form.querySelector('[data-replan-preview]'), {
                    url: function () { return previewUrl({ kind: 'replan', id: P.id }); },
                    movedTitle: '옮겨질 작업',
                    noMoves: '대상 없음'
                });
                preview.now();
            },
            onConflict: function (form, sheet) {
                sheet.clearConflictNotes();
                if (preview) preview.now();
                return '다른 사용자가 일정을 바꿈. 목록을 확인 후 다시 저장';
            },
            onClose: function () { if (preview) preview.stop(); },
            onSubmit: async function (form) {
                var r = preview && preview.result();
                if (!r || !r.moved.length) { App.toast('옮길 작업 없음'); return false; }
                await api('Replan', {
                    projectId: P.id, reason: form.elements.reason.value, reasonCode: reasonCodeOf(form), version: P.version,
                    rows: r.moved.map(function (m) { return { workId: m.id, version: m.version, planStart: m.newStart, planEnd: m.newEnd }; })
                });
                App.toast('작업 ' + r.moved.length + '건 이동 완료');
            }
        });
    }

    // 작업 시트의 진행 내용: 그 작업의 활동만 서버에서 따로 받는다(과제 데이터에는 최근 활동 일부만 있다)
    function workFeedItemHtml(a) {
        return '<li><div class="feed-text' + (a.deleted ? ' muted' : '') + '">' + (a.type === 'comment' && !a.deleted ? App.richText(a.text) : esc(a.text)) + '</div>' +
            ((a.mentions || []).length ? '<div class="feed-mentions">' + a.mentions.map(function (m) { return '<span class="chip accent mention-chip">@' + esc(m.name) + '</span>'; }).join('') + '</div>' : '') +
            (a.reason ? '<div class="feed-reason">' + esc(a.reason) + '</div>' : '') +
            '<div class="feed-meta">' + esc(a.user) + ' · ' + App.timeTag(a.at) + '</div></li>';
    }

    // box: 시트의 [data-feed]. 처음 받을 때는 목록을 바꾸고, '더 보기'는 뒤에 붙인다.
    // 처음부터 다시 받을 때(진행 내용 등록 뒤)는 세대(data-gen)를 올린다 — 그 전에 나간 '더 보기' 응답은 옛 목록의 커서라 버린다
    async function loadWorkFeed(box, workId, beforeId) {
        var gen = +(box.dataset.gen || 0) + (beforeId ? 0 : 1);
        if (!beforeId) {
            box.dataset.gen = String(gen);
            box.innerHTML = '<li class="muted">불러오는 중…</li>';
        }
        try {
            var r = await fetchActivities(beforeId, workId);
            if (!box.isConnected || +box.dataset.gen !== gen) return;
            var old = box.querySelector('[data-work-more]');
            if (old) old.remove();
            var html = r.activities.map(workFeedItemHtml).join('');
            if (!beforeId) box.innerHTML = html || '<li class="muted">기록 없음</li>';
            else box.insertAdjacentHTML('beforeend', html);
            var last = r.activities[r.activities.length - 1];
            if (r.more && last) {
                box.insertAdjacentHTML('beforeend', '<li data-work-more><button type="button" class="btn small ghost">' + icon('down') + '더 보기</button></li>');
                var moreBtn = box.querySelector('[data-work-more] button');
                // 응답이 올 때까지 잠근다 — 두 번 누르면 같은 쪽을 두 번 받아 같은 활동이 두 번 붙는다
                moreBtn.addEventListener('click', function () { return App.busy(moreBtn, function () { return loadWorkFeed(box, workId, last.id); }); });
            }
        } catch (err) {
            if (!box.isConnected || +box.dataset.gen !== gen) return;
            if (!beforeId) box.innerHTML = '<li class="muted">불러오지 못함. ' + esc(err.message) + '</li>';
            else App.toast(err.message, 'error');
        }
    }

    // 작업 여러 개 추가(붙여넣기) — works-paste.js
    function openWorksPaste(s) {
        if (!s) return;
        WorksPaste.open({ stage: s, api: api, previewUrl: detailUrl('PreviewWorks') });
    }

    // 새 작업의 기본 목표 일정: 단계 일정 안(간트의 단계 목표 막대와 같은 구간 — 앞 단계 목표일 다음 날 ~ 단계 목표일).
    // 오늘이 그 구간 안이면 오늘부터. 목표일이 없는 단계는 오늘부터 1주
    function stageWindow(stage) {
        // 시작 하한(workMin)은 서버가 정한 단계 시작일(Rules.StageStart) — 작업은 이보다 먼저 시작할 수 없다
        var from = stage.workMin || today;
        if (!stage.targetDate) { if (today > from) from = today; return { from: from, to: D.add(from, 7) }; }
        if (from > stage.targetDate) from = stage.targetDate;
        if (today > from && today <= stage.targetDate) from = today;
        return { from: from, to: stage.targetDate };
    }

    // tab: 처음 보일 칸(간트 막대를 눌렀을 때 — 'plan'·'progress'). 새 작업은 정보·일정을 한 칸에 모은다
    function openWorkSheet(w, stageId, tab) {
        var isNew = !w;
        if (isNew && !P.stages.length) { App.toast('단계를 먼저 추가', 'error'); return; }

        var sid = isNew ? stageId : w.stageId;
        var stage = stageById(sid) || P.stages[0];
        var refreshUi = function () {};      // onOpen 이 채운다
        var win = isNew ? stageWindow(stage) : null;
        var planStart = isNew ? win.from : w.planStart;
        var planEnd = isNew ? win.to : w.planEnd;

        // 단계 목록과 선행 작업 후보는 지금 화면의 과제(P)로 그린다. 동시 수정 뒤에는 최신 과제로 다시 그린다 —
        // 그 사이 다른 사람이 만든 단계·작업이 목록에 없으면 그 값을 고를 수도, 다시 저장할 때 지킬 수도 없다
        function stageOptionsHtml(selectedId) {
            return P.stages.map(function (s) {
                return '<option value="' + s.id + '"' + (s.id === selectedId ? ' selected' : '') + '>' + esc(s.name) + '</option>';
            }).join('');
        }
        // 선행 칸: 고른 선행을 칩으로 보이는 단추 + 숨은 입력(저장·바뀜 판단은 이 값으로 — 'id:유형:간격,…'). 누르면 선택기(link-picker.js)
        function linkFieldHtml() {
            return '<div class="field" data-field="predecessors"><span class="label">선행 <span class="opt">선택</span>' + helpQ('links', '의존 관계: 유형과 간격') + '</span>' +
                '<button type="button" class="lp-cell wrap" data-links aria-haspopup="dialog" aria-label="선행 작업"></button><input type="hidden" name="links" value="" />' +
                '<p class="fit-note" data-fit-note hidden></p>' +
                (isNew ? '<span class="hint" data-pre-auto-note hidden>시작일을 앞당겨 기본 선행 해제</span>' : '') + '</div>';
        }
        function selectedLinks(form) {
            return form.elements.links.value.split(',').filter(Boolean).map(function (x) {
                var b = x.split(':');
                return { predecessorId: +b[0], type: b[1], lagDays: +b[2] };
            });
        }
        // 값과 칩을 함께 바꾼다. 그사이 삭제된 작업은 뺀다
        function setLinks(form, links) {
            links = links.filter(function (l) { return !!workById(l.predecessorId); });
            form.elements.links.value = links.map(function (l) { return l.predecessorId + ':' + l.type + ':' + l.lagDays; }).join(',');
            form.querySelector('[data-links]').innerHTML = LinkPicker.chips(links.map(function (l) { return { id: l.predecessorId, type: l.type, lag: l.lagDays }; }),
                function (id) { return workById(id).title; }) + icon('down');
        }
        function bindLinks(form, onPick) {
            var btn = form.querySelector('[data-links]');
            btn.addEventListener('click', function () {
                LinkPicker.open(btn, {
                    group: (stageById(+form.elements.stageId.value) || {}).name,
                    items: allWorks().filter(function (x) { return isNew || x.work.id !== w.id; }).map(function (x) {
                        return { id: x.work.id, title: x.work.title, group: x.stage.name, dates: D.md(x.work.planStart) + '~' + D.md(x.work.planEnd) };
                    }),
                    links: selectedLinks(form).map(function (l) { return { id: l.predecessorId, type: l.type, lag: l.lagDays }; }),
                    onChange: function (list) {
                        setLinks(form, list.map(function (l) { return { predecessorId: +l.id, type: l.type, lagDays: l.lag }; }));
                        onPick();
                    }
                });
            });
        }
        // 선행을 고르기 전 일정. 값이 있는 동안 서버가 선행과 겹치면 뒤로 옮긴 일정을 주고(미리보기의 fit) 날짜 칸에 채운다 —
        // 고른 선행을 다시 풀면 원래 날짜로 돌아온다. 사람이 날짜를 고치면 그 날짜를 지킨다(null)
        var fitBase = null;
        var baseLinks = isNew ? [] : savedLinks(w.id);
        var stageOptions = stageOptionsHtml(stage.id);

        // 시트는 세 칸으로 나눈다: 정보(이름·담당·메모) · 일정(목표·선행) · 진행(진행률·실적·진행 내용)
        var planStatus = '', progressStatus = '';
        if (!isNew) {
            if (w.depViolation) planStatus += '<p class="form-error">' + icon('link') + '<span>선행보다 먼저 시작함. 일정 조정</span></p>';
            if (w.closedOn) progressStatus += '<div class="form-note">' + icon('check') + '<div>단계 완료 ' + D.md(w.closedOn) + ' 로 종료</div></div>';
            var bits = [];
            if (w.float != null && !w.closedOn) bits.push(w.float <= 0 ? '여유 없음' : '여유 ' + w.float + '근무일');
            if (w.baselineStart) bits.push('계획 일정 ' + D.md(w.baselineStart) + ' ~ ' + D.md(w.baselineEnd));
            if (bits.length) planStatus += '<div class="form-note">' + (w.critical ? icon('bolt') : icon('pin')) + '<span>' + bits.join(' · ') + '</span></div>';
        }

        // 진행 칸 맨 위 '빠른 갱신'(내 할 일과 같은 조각 — quick.js): 진행률 칩·오늘 시작/완료·진행 내용 한 줄. 진행률 직접 입력은 슬라이더다
        var quickHtml = Quick.html({ progress: isNew ? 0 : w.progress, actualStart: isNew ? null : w.actualStart, actualEnd: isNew ? null : w.actualEnd }, {
            noteMax: LIM.text, label: '빠른 갱신',
            custom: '<span class="range-row" data-field="progress"><input type="range" name="progress" min="0" max="100" step="5" value="' + (isNew ? 0 : w.progress) + '" aria-label="진행률" /><output></output></span>'
        });
        if (isNew) quickHtml = quickHtml.replace(/<input type="text" class="quick-note"[^>]*>/, '');     // 새 작업은 저장 뒤에 진행 내용을 남긴다

        var infoPane = field('title', '작업명', '<input name="title" maxlength="' + LIM.workTitle + '" required value="' + esc(isNew ? '' : w.title) + '" />') +
            field('stageId', '단계', '<select name="stageId">' + stageOptions + '</select>') +
            '<div class="field-row">' +
            field('owner', '담당', '<input name="owner" maxlength="' + LIM.userName + '" list="dl-users" autocomplete="off" value="' + esc(isNew ? data.me.name : w.owner || '') + '" />') +
            field('coOwner', '부담당', '<input name="coOwner" maxlength="' + LIM.userName + '" list="dl-users" autocomplete="off" value="' + esc(isNew ? '' : w.coOwner || '') + '" />', true) +
            '</div>' +
            field('note', '메모', '<textarea name="note" rows="2" maxlength="' + LIM.workNote + '">' + esc(isNew ? '' : w.note || '') + '</textarea>', true);

        var planPane = planStatus +
            '<div class="field-row">' +
            field('planStart', '목표 시작', '<input type="date" name="planStart" data-range-start="plan" required value="' + planStart + '"' + (isNew && stage.workMin ? ' min="' + stage.workMin + '"' : '') + ' />') +
            field('planEnd', '목표 종료', '<input type="date" name="planEnd" data-range-end="plan" required value="' + planEnd + '" />') +
            '</div><span class="hint" data-plan-hint></span>' +
            (isNew ? '' : '<div data-reason hidden>' +
                field('reason', '변경 사유' + helpQ('reason', '목표일 변경 사유'), '<textarea name="reason" rows="2" maxlength="' + LIM.reason + '" placeholder="사유"></textarea>') + reasonCodeHtml() + '</div>') +
            linkFieldHtml() +
            // 저장 전 미리보기: 근무일 수·휴일 안내, 함께 밀리는 후행 작업, 단계 예상 종료, 저장이 막히는 이유 (서버 계산)
            '<div data-work-preview></div>';

        var progressPane = progressStatus + quickHtml +
            '<div class="field-row">' +
            field('actualStart', '실적 시작', '<input type="date" name="actualStart" data-range-start="actual" value="' + (isNew ? '' : w.actualStart || '') + '" />', true) +
            field('actualEnd', '실적 종료', '<input type="date" name="actualEnd" data-range-end="actual" value="' + (isNew ? '' : w.actualEnd || '') + '" />', true) +
            '</div>' +
            '<p class="form-warn" data-future hidden>' + icon('alert') + '<span>실적 일자가 미래</span></p>';
        if (!isNew) {
            progressPane += '<div class="sheet-section"><h3>진행 내용</h3><ul class="mini-feed" data-feed></ul>' +
                '<textarea data-comment data-draft="comment" rows="2" maxlength="' + LIM.text + '" placeholder="진행 내용 (@ 로 알릴 사람, 이미지 붙여넣기)" aria-label="진행 내용"></textarea>' +
                '<div data-work-mentions data-field="mentions"></div>' +
                '<div class="inline-btns"><button type="button" class="btn small" data-add-comment>' + icon('comment') + '등록</button>' +
                '<button type="button" class="btn small" data-add-image>' + icon('clip') + '이미지</button></div></div>';
        }
        // 새 작업(C안 — 사용자 요청 '작업 편의성'): 자주 쓰는 칸만 위에 — 작업명 · 담당 · 선행 · 시작 · 근무일 · 종료.
        // 처음 일정은 서버가 고른 선행이 끝난 다음 근무일부터 기본 기간으로 정한다(SuggestWork). 단계·부담당·메모는 '자세히'에 접어 둔다.
        // 진행 칸은 저장 뒤에 쓰므로 숨겨 둔다(입력 이름은 그대로 쓴다)
        var newHtml = '';
        if (isNew) {
            newHtml = '<div class="form">' +
                field('title', '작업명', '<input name="title" maxlength="' + LIM.workTitle + '" required placeholder="여러 줄 붙여넣기 = 여러 개 추가" />') +
                '<div class="field-row">' +
                field('owner', '담당', '<input name="owner" maxlength="' + LIM.userName + '" list="dl-users" autocomplete="off" value="' + esc(data.me.name) + '" />') +
                linkFieldHtml() +
                '</div>' +
                '<div class="field-row three">' +
                field('planStart', '목표 시작', '<input type="date" name="planStart" data-range-start="plan" required value="' + planStart + '"' + (stage.workMin ? ' min="' + stage.workMin + '"' : '') + ' />') +
                field('days', '근무일', '<input type="number" name="days" min="1" max="999" inputmode="numeric" />') +
                field('planEnd', '목표 종료', '<input type="date" name="planEnd" data-range-end="plan" required value="' + planEnd + '" />') +
                '</div><span class="hint" data-plan-hint></span> <span class="hint" data-stage-window></span>' +
                '<div data-work-preview></div>' +
                '<details class="more-fields" data-more><summary>' + icon('plus') + '자세히: 단계 · 부담당 · 메모</summary><div class="form">' +
                field('stageId', '단계', '<select name="stageId">' + stageOptions + '</select>') +
                field('coOwner', '부담당', '<input name="coOwner" maxlength="' + LIM.userName + '" list="dl-users" autocomplete="off" />', true) +
                field('note', '메모', '<textarea name="note" rows="2" maxlength="' + LIM.workNote + '"></textarea>', true) +
                '</div></details></div>' +
                '<div hidden>' + progressPane + '</div>';
        }
        var html = isNew
            ? newHtml
            : '<div data-pane="info">' + infoPane + '</div><div data-pane="plan">' + planPane + '</div><div data-pane="progress">' + progressPane + '</div>';

        // 동시 수정 뒤 '다른 사용자가 바꾼 값' 표시용 이름
        function linksText(links) {
            return (links || []).map(function (l) {
                var x = workById(l.predecessorId);
                return x ? x.title + '(' + linkLabel(l.type, l.lagDays) + ')' : '';
            }).filter(Boolean).join(', ') || '없음';
        }
        // 새 작업 팝업의 처음 선행과 처음 일정(서버 제안)
        var datesTouched = false;
        function stageWorksOf(stageId) {
            var st = stageById(stageId);
            return st ? st.works.slice().sort(function (a, b) { return a.planEnd < b.planEnd ? -1 : a.planEnd > b.planEnd ? 1 : a.id - b.id; }) : [];
        }
        function bindNewWork(form, sheet, f) {
            var winNote = form.querySelector('[data-stage-window]');
            var showWin = function (st) { winNote.textContent = st && st.targetDate ? '단계 ' + st.name + ' ~ ' + D.md(st.targetDate) : '단계 목표일 미정'; };
            async function suggest() {
                if (datesTouched) return;
                var days = +f.days.value || null;
                try {
                    var r = await App.get(detailUrl('SuggestWork') + '&stageId=' + f.stageId.value + '&links=' + encodeURIComponent(linksParam(selectedLinks(form))) + (days ? '&days=' + days : ''));
                    if (datesTouched) return;
                    // 사람이 아직 아무것도 적지 않았으면 제안 값을 '처음 값'으로 본다(닫을 때 버릴지 묻지 않게)
                    var clean = !sheet.isDirty();
                    f.planStart.value = r.start;
                    f.planEnd.value = r.end;
                    f.days.value = r.days;
                    if (clean) sheet.markInitial();
                    preview.update();
                } catch (err) { /* 처음 일정은 도움일 뿐 — 날짜 칸은 그대로 */ }
            }
            // 단계의 가장 늦게 끝나는 작업 뒤로 잇는다
            function linkLast() {
                var l = stageWorksOf(+f.stageId.value);
                setLinks(form, l.length ? [{ predecessorId: l[l.length - 1].id, type: 'fs', lagDays: 0 }] : []);
            }
            linkLast();
            showWin(stageById(+f.stageId.value));
            suggest();
            // 처음 고른 선행은 추측이다: 사람이 그 선행이 끝나기 전으로 시작을 적으면 풀어 준다(직접 고른 선행은 그대로 — 저장 전 미리보기가 막는 이유를 보인다)
            var predAuto = true;
            var autoNote = form.querySelector('[data-pre-auto-note]');
            // 날짜를 아직 고치지 않았으면 처음 일정을 다시 받고, 고쳤으면 겹칠 때만 옮긴다(pickedLinks)
            sheet.pickedNew = function () {
                predAuto = false;
                autoNote.hidden = true;
                if (datesTouched) return false;
                suggest();
                return true;
            };
            var releaseAuto = function () {
                var pre = predAuto ? selectedLinks(form)[0] : null;
                var x = pre && workById(pre.predecessorId);
                if (!x || !f.planStart.value || f.planStart.value > x.planEnd) return;
                setLinks(form, []);
                autoNote.hidden = false;
                preview.update();
            };
            f.planStart.addEventListener('input', releaseAuto);
            f.planStart.addEventListener('change', releaseAuto);
            f.stageId.addEventListener('change', function () {
                var st = stageById(+f.stageId.value);
                showWin(st);
                if (st && st.workMin) f.planStart.min = st.workMin;
                linkLast();
                suggest();
            });
            ['planStart', 'planEnd'].forEach(function (n) { f[n].addEventListener('input', function () { datesTouched = true; }); });
            // 종료를 묻는 사이 사람이 종료를 직접 고치거나 시작·근무일을 다시 바꾸면 늦게 온 답은 버린다(입력한 종료를 덮어쓰지 않게)
            var endAsk = 0;
            f.planEnd.addEventListener('input', function () { endAsk++; });
            var fillEnd = async function (days) {
                var ask = ++endAsk;
                var r = await App.get(detailUrl('WorkEnd') + '&start=' + f.planStart.value + '&days=' + days);
                if (ask !== endAsk) return;
                f.planEnd.value = r.end;
                preview.update();
            };
            // 근무일을 고치면 종료를 서버가 정한다(시작은 그대로)
            f.days.addEventListener('change', async function () {
                var d = +f.days.value;
                if (!(d >= 1) || !f.planStart.value) return;
                try {
                    await fillEnd(d);
                } catch (err) { sheet.setError(err.message, 'days'); }
            });
            // 시작을 옮기면 근무일을 지켜 종료도 옮긴다 (기간 달력으로 시작·종료를 함께 고른 때는 고른 종료 그대로)
            f.planStart.addEventListener('change', async function (e) {
                if (e.dpRange) return;
                var d = +f.days.value;
                if (!(d >= 1) || !f.planStart.value) return;
                try { await fillEnd(d); } catch (err) { /* 미리보기가 알린다 */ }
            });
            // 종료를 직접 고치면 근무일 칸을 서버가 센 값으로 맞춘다(근무일 계산은 WorkCalendar — /api/workdays)
            f.planEnd.addEventListener('change', async function () {
                var a = f.planStart.value, b = f.planEnd.value;
                if (!a || !b || b < a) return;
                try {
                    var r = await App.get(App.url('/api/workdays?from=' + a + '&to=' + b));
                    if (f.planStart.value === a && f.planEnd.value === b) f.days.value = r.workDays;
                } catch (err) { /* 근무일 칸만 그대로 */ }
            });
            // 작업명 칸에 여러 줄을 붙여 넣으면 '작업 여러 개 추가'로 넘긴다
            f.title.addEventListener('paste', function (e) {
                var text = (e.clipboardData || window.clipboardData).getData('text');
                if (!text || text.trim().indexOf('\n') < 0) return;
                e.preventDefault();
                var st = stageById(+f.stageId.value);
                sheet.close();
                openWorksPaste(st, text);
            });
            // '저장 후 계속 추가': 날짜를 서버 제안 그대로 두었으면 방금 만든 작업 뒤로 다음 작업을 잇는다.
            // 사람이 날짜를 고쳤으면(같은 날 여러 작업 등) 날짜·선행을 그대로 둔다
            sheet.chainAfter = function (id) {
                if (datesTouched) return;
                predAuto = true;
                setLinks(form, [{ predecessorId: id, type: 'fs', lagDays: 0 }]);
                suggest();
            };
        }

        var preview = null;
        var continueNext = false;    // '저장 후 계속 추가'로 제출했는가
        var workConflict = null;     // 아래 onConflict — 삭제가 409 일 때도 같은 맞추기를 한다

        App.sheet({
            title: isNew ? '작업 추가' : '작업 · ' + w.title,
            html: html,
            tabs: isNew ? null : [{ key: 'info', label: '정보' }, { key: 'plan', label: '일정' }, { key: 'progress', label: '진행' }],
            tab: isNew ? null : 'progress',
            forceTab: isNew ? null : tab,
            tabKey: isNew ? null : 'sheet.tab.work',
            primary: isNew ? '추가' : '저장',
            draftKey: 'work.' + (isNew ? 'new.' + P.id : w.id),
            onConflict: isNew ? null : workConflict = function (form, sheet) {
                var cur = workById(w.id);
                if (!cur) return '다른 사용자가 작업을 삭제함';
                sheet.clearConflictNotes();
                var f = form.elements;
                // 고른 값은 그대로 두고 목록만 최신 과제로 다시 그린다. 고른 단계가 없어졌으면 최신 단계로 둔다(아래 비교에서 안내)
                var myStage = +f.stageId.value;
                var stageGone = !stageById(myStage);
                f.stageId.innerHTML = stageOptionsHtml(stageGone ? cur.stageId : myStage);
                mergeField(sheet, f.title, 'title', w.title, cur.title);
                mergeField(sheet, f.stageId, 'stageId', w.stageId, cur.stageId, (stageById(cur.stageId) || {}).name || '');
                if (stageGone) sheet.conflictNote('stageId', ((stageById(cur.stageId) || {}).name || '') + ' (고른 단계는 삭제됨)', true);
                mergeField(sheet, f.owner, 'owner', w.owner, cur.owner, cur.owner || '없음');
                mergeField(sheet, f.coOwner, 'coOwner', w.coOwner, cur.coOwner, cur.coOwner || '없음');
                mergeField(sheet, f.planStart, 'planStart', w.planStart, cur.planStart);
                mergeField(sheet, f.planEnd, 'planEnd', w.planEnd, cur.planEnd);
                mergeField(sheet, f.actualStart, 'actualStart', w.actualStart, cur.actualStart, cur.actualStart || '없음');
                mergeField(sheet, f.actualEnd, 'actualEnd', w.actualEnd, cur.actualEnd, cur.actualEnd || '없음');
                mergeField(sheet, f.progress, 'progress', w.progress, cur.progress, cur.progress + '%');
                mergeField(sheet, f.note, 'note', w.note, cur.note);
                // 선행 연결(작업·유형·간격 묶음)도 같은 방법: 내가 고치지 않았으면 최신 선행으로 맞춘다.
                var key = function (links) {
                    return (links || []).map(function (l) { return l.predecessorId + ':' + l.type + ':' + l.lagDays; }).sort().join(',');
                };
                var mine = selectedLinks(form);
                var latest = savedLinks(cur.id);
                var untouched = key(mine) === key(baseLinks);
                LinkPicker.close();
                setLinks(form, untouched ? latest : mine);
                fitBase = null;
                if (key(baseLinks) !== key(latest)) sheet.conflictNote('predecessors', linksText(latest), untouched);
                baseLinks = latest;
                w = cur;
                refreshUi();
                return CONFLICT;
            },
            danger: isNew ? null : {
                label: '작업 삭제',
                onClick: async function (sheet) {
                    var ok = await App.confirm({ title: '작업 삭제', message: '"' + w.title + '" 작업 삭제 (되돌릴 수 없음)', verb: '작업 삭제' });
                    if (!ok) return;
                    try {
                        // 시트를 연 뒤 다른 사람이 실적·일정을 적었으면 모르고 지우지 않게 본 버전을 함께 보낸다
                        await api('DeleteWork', { id: w.id, version: w.version });
                        sheet.close();
                        App.toast('작업 삭제 완료');
                    } catch (err) {
                        var message = err.message;
                        if (err.status === 409 && workConflict) message = workConflict(sheet.form, sheet) || message;
                        sheet.setError(message, err.field);
                    }
                }
            },
            onOpen: function (form, sheet) {
                var f = form.elements;
                var out = form.querySelector('output');
                var reasonBox = form.querySelector('[data-reason]');
                var future = form.querySelector('[data-future]');
                var planHint = form.querySelector('[data-plan-hint]');
                var fitNote = form.querySelector('[data-fit-note]');
                setLinks(form, baseLinks);
                ['planStart', 'planEnd'].forEach(function (n) { f[n].addEventListener('input', function () { fitBase = null; }); });

                function sync() {
                    // 종료일이 있으면 100% 로 고정
                    if (f.actualEnd.value) { f.progress.value = 100; f.progress.disabled = true; }
                    else f.progress.disabled = false;
                    out.textContent = f.progress.value + '%';
                    Quick.update(form.querySelector('[data-quick]'), { progress: +f.progress.value, actualStart: f.actualStart.value, actualEnd: f.actualEnd.value });
                    var now = userToday();
                    future.hidden = !((f.actualStart.value && f.actualStart.value > now) || (f.actualEnd.value && f.actualEnd.value > now));
                    if (reasonBox) reasonBox.hidden = isNew || !needsReason() || !(f.planStart.value !== w.planStart || f.planEnd.value !== w.planEnd);
                }
                ['planStart', 'planEnd', 'actualStart', 'actualEnd', 'progress'].forEach(function (n) { f[n].addEventListener('input', sync); });

                // 미리보기: 목표 일정·단계·선행 연결·실적이 바뀔 때마다 (근무일 수는 서버 값만 쓴다).
                // 실적 시작이 있으면 밀기·선행 검사 대상이 아니므로 시트의 실적·진행률도 보내 저장과 같은 기준으로 보게 한다
                preview = PlanPreview.attach(form.querySelector('[data-work-preview]'), {
                    url: function () {
                        if (!f.planStart.value || !f.planEnd.value) return null;
                        return previewUrl({
                            kind: 'work', id: isNew ? null : w.id, stageId: +f.stageId.value,
                            from: fitBase ? fitBase.from : f.planStart.value, to: fitBase ? fitBase.to : f.planEnd.value, fit: fitBase ? 'true' : null, links: linksParam(selectedLinks(form)),
                            actualStart: f.actualStart.value, actualEnd: f.actualEnd.value, progress: String(+f.progress.value || 0),
                            clientToday: App.localToday()
                        });
                    },
                    onResult: function (r) {
                        var fit = fitBase && r && r.fit;
                        if (fit) {
                            f.planStart.value = fit.start;
                            f.planEnd.value = fit.end;
                            fitNote.innerHTML = fit.moved ? '<span>' + fitText(fitBase.from, fitBase.to, fit) + '</span>' : '';
                            sync();
                        }
                        fitNote.hidden = !(fit && fit.moved);
                        planHint.textContent = r && r.workDays != null && !f.days ? '근무일 ' + r.workDays + '일' : '';
                        if (f.days && r && r.workDays != null && document.activeElement !== f.days && f.days.value !== String(r.workDays)) {
                            // 서버가 센 근무일을 넣을 뿐이다 — 사람이 아직 아무것도 적지 않았으면 닫을 때 버릴지 묻지 않게
                            var clean = !sheet.isDirty();
                            f.days.value = r.workDays;
                            if (clean) sheet.markInitial();
                        }
                    }
                });
                ['planStart', 'planEnd', 'actualStart', 'actualEnd', 'progress'].forEach(function (n) { f[n].addEventListener('input', function () { preview.update(); }); });
                // 단계를 바꾸면 시작 하한(단계 시작일)도 그 단계로
                f.stageId.addEventListener('change', function () { var st = stageById(+f.stageId.value); if (isNew && st && st.workMin) f.planStart.min = st.workMin; preview.update(); });
                bindLinks(form, function () {
                    if (isNew && sheet.pickedNew()) { preview.update(); return; }
                    if (!fitBase && f.planStart.value && f.planEnd.value) fitBase = { from: f.planStart.value, to: f.planEnd.value };
                    preview.now();
                });
                // 새 작업: 처음 선행·근무일·처음 일정 (사람이 날짜를 고치면 그 뒤로는 선행·단계를 바꿔도 날짜를 그대로 둔다)
                if (isNew) bindNewWork(form, sheet, f);
                preview.now();
                App.nameHint(f.owner, data.users, isNew ? null : w.owner);
                App.nameHint(f.coOwner, data.users, isNew ? null : w.coOwner);
                // 빠른 갱신 조각: 칩·'오늘' 단추는 아래 입력칸(진행률·실적)을 채울 뿐이고 저장은 시트의 저장 단추로 한다.
                // '오늘'은 접속한 PC 의 날짜 (해외 법인에서 저녁에 눌러도 그 나라 날짜, App.userToday)
                var quick = form.querySelector('[data-quick]');
                Quick.bind(quick, {
                    progress: function (v) { f.progress.value = v; sync(); preview.update(); },
                    start: function () { f.actualStart.value = userToday(); sync(); preview.update(); },
                    end: function () {
                        if (!f.actualStart.value) f.actualStart.value = userToday();
                        f.actualEnd.value = userToday();
                        sync();
                        preview.update();
                    }
                });
                sync();
                refreshUi = function () { sync(); preview.update(); };

                var addComment = form.querySelector('[data-add-comment]');
                if (addComment) {
                    var workMentions = Collab.mentions(form.querySelector('[data-work-mentions]'), form.querySelector('[data-comment]'), people);
                    bindImageInsert(form.querySelector('[data-comment]'), form.querySelector('[data-add-image]'), w.stageId, function (m) { sheet.setError(m); });
                    addComment.addEventListener('click', function () {
                        var box = form.querySelector('[data-comment]');
                        // 응답이 올 때까지 다시 눌리지 않게 잠근다 (같은 진행 내용이 두 번 등록되지 않게)
                        return App.busy(addComment, async function () {
                            try {
                                await api('Comment', { projectId: P.id, stageId: w.stageId, workId: w.id, text: box.value, mentions: workMentions.ids() });
                                workMentions.reset();
                                box.value = '';
                                box.defaultValue = '';
                                sheet.saveDraft();
                                await loadWorkFeed(form.querySelector('[data-feed]'), w.id);
                                sheet.setError(null);
                            } catch (err) { sheet.setError(err.message, err.field); }
                        });
                    });
                }
                if (!isNew) loadWorkFeed(form.querySelector('[data-feed]'), w.id);

                // 새 작업: '저장 후 계속 추가' — 저장한 뒤 작업명만 비우고(담당·날짜·단계·선행은 그대로) 다음 작업을 이어서 넣는다.
                // 제출 단추는 '추가' 하나로 두어 입력칸의 Enter 는 늘 '추가'가 되게 한다
                if (isNew) {
                    var foot = sheet.el.querySelector('.sheet-foot');
                    var cont = document.createElement('button');
                    cont.type = 'button';
                    cont.className = 'btn';
                    cont.setAttribute('data-continue', '');
                    cont.textContent = '저장 후 계속 추가';
                    cont.addEventListener('click', function () { continueNext = true; form.requestSubmit(); });
                    foot.insertBefore(cont, foot.querySelector('button[type=submit]'));
                }
            },
            onClose: function () { LinkPicker.close(); if (preview) preview.stop(); },
            onSubmit: async function (form, sheet) {
                var again = continueNext;
                continueNext = false;
                var f = form.elements;
                var quickNote = Quick.note(form);
                if (fitBase) await preview.settled();     // 선행을 고르자마자 저장해도 맞춘 일정으로
                await api('SaveWork', {
                    id: isNew ? null : w.id,
                    stageId: +f.stageId.value,
                    title: f.title.value,
                    owner: f.owner.value,
                    coOwner: f.coOwner.value,
                    planStart: f.planStart.value || null,
                    planEnd: f.planEnd.value || null,
                    actualStart: f.actualStart.value || null,
                    actualEnd: f.actualEnd.value || null,
                    progress: +f.progress.value,
                    note: f.note.value,
                    reason: f.reason ? f.reason.value : null,
                    reasonCode: f.reason && f.reason.value ? reasonCodeOf(form) : null,
                    version: isNew ? null : w.version,
                    links: selectedLinks(form),
                    clientToday: App.localToday()
                });
                if (isNew && again) {
                    fitBase = null;
                    var added = f.title.value.trim();
                    // 다음 작업은 방금 만든 작업 뒤로 이어지게: 선행을 그 작업으로 바꾸고 일정을 다시 받는다
                    var made = allWorks().filter(function (x) { return x.stage.id === +f.stageId.value && x.work.title === added; })
                        .sort(function (a, b) { return b.work.id - a.work.id; })[0];
                    if (made && sheet.chainAfter) sheet.chainAfter(made.work.id);
                    f.title.value = '';
                    if (sheet.markClean) sheet.markClean();
                    sheet.setError(null);
                    if (preview) preview.update();
                    f.title.focus();
                    App.toast('\'' + added + '\' 추가 완료');
                    return false;
                }
                // 빠른 갱신의 진행 내용 한 줄은 저장 뒤 이 작업의 진행 내용(댓글)으로 남긴다
                if (quickNote && !isNew) {
                    try {
                        await api('Comment', { projectId: P.id, stageId: +f.stageId.value, workId: w.id, text: quickNote });
                    } catch (err) { App.toast('저장했지만 진행 내용은 남기지 못함: ' + err.message, 'error'); }
                }
                App.toast(isNew ? '작업 추가 완료' : '작업 저장 완료');
            }
        });
    }

    // ── 시트: 과제 상태·복제·계획 일정 ─────────────────────────────────
    // preset: 미리 고를 상태 (정보 탭의 '과제 중단'은 dropped)
    function openStateSheet(preset) {
        var options = [];
        if (P.state !== 'active') options.push(['active', '진행으로 되돌리기']);
        if (P.state === 'active') options.push(['hold', '보류']);
        if (P.state !== 'dropped') options.push(['dropped', '중단']);

        var html = '<div class="field" data-field="state"><span class="label">바꿀 상태</span><div class="choice-row">' +
            options.map(function (o, i) {
                return '<label class="choice"><input type="radio" name="state" value="' + o[0] + '"' + ((preset ? o[0] === preset : i === 0) ? ' checked' : '') + ' /><span>' + o[1] + '</span></label>';
            }).join('') + '</div></div>' +
            field('reason', '사유 <span class="opt">보류·중단 필수</span>', '<textarea name="reason" rows="3" maxlength="' + LIM.reason + '" placeholder="사유"></textarea>');

        var opened = P.state;
        App.sheet({
            title: '상태 변경',
            html: html,
            primary: '변경',
            draftKey: 'state.' + P.id,
            // 버전은 저장할 때의 P.version 을 쓰므로(충돌 뒤 api 가 P 를 최신으로 바꾼다) 바뀐 상태만 알린다
            onConflict: function (form, sheet) {
                sheet.clearConflictNotes();
                if (P.state !== opened) sheet.conflictNote('state', P.chip.text);
                opened = P.state;
                return CONFLICT;
            },
            onSubmit: async function (form) {
                await api('State', { projectId: P.id, state: form.elements.state.value, reason: form.elements.reason.value, version: P.version });
                App.toast('상태 변경 완료');
            }
        });
    }

    // 복제: 다른 라인·법인에 같은 과제를 펼치는 일이 많아 위치와 담당을 함께 정한다(기본: 원본 위치, 나)
    async function openCloneSheet() {
        var locations;
        try { locations = (await App.get(detailUrl('Locations'))).locations; }
        catch (err) { App.toast(err.message, 'error'); return; }
        var picker = null;
        App.sheet({
            title: '과제 복제',
            html: field('title', '새 과제명', '<input name="title" maxlength="' + LIM.projectTitle + '" required value="' + esc(P.title + ' (복제)') + '" />') +
                field('startDate', '착수일', '<input type="date" name="startDate" required value="' + today + '" />') +
                '<div class="field" data-field="locationId"><span class="label">위치</span>' + LocationPicker.html('clone') + '</div>' +
                field('owner', '담당', '<input name="owner" maxlength="' + LIM.userName + '" list="dl-users" autocomplete="off" value="' + esc(data.me.name) + '" />') +
                '<label class="check"><input type="checkbox" name="works" checked />작업과 의존 관계도 복사</label>' +
                '<span class="hint">단계·체크리스트·내역을 복사함. 날짜는 새 착수일에 맞춤. 실적·활동·첨부·계획 일정은 제외. 작업 담당은 원본 그대로</span>',
            primary: '복제',
            onOpen: function (form) {
                picker = LocationPicker.bind(form.querySelector('[data-location-picker]'), locations, P.locationId);
                App.nameHint(form.elements.owner, data.users || [], null);
            },
            onSubmit: async function (form) {
                var f = form.elements;
                var loc = picker.value();
                if (!loc) {
                    var bad = new Error('법인 선택');
                    bad.field = 'locationId';
                    throw bad;
                }
                var r = await App.post(detailUrl('Clone'), {
                    projectId: P.id, title: f.title.value, startDate: f.startDate.value || null, includeWorks: f.works.checked,
                    locationId: loc, owner: f.owner.value
                });
                window.location.href = r.redirect;
                return false;
            }
        });
    }

    // 계획 일정 확정. 다시 확정하면 '계획 일정 대비 +n일'이 0 으로 돌아가므로 사유를 받고(이력에 직전·새 목표 종료가 남는다), 과제 버전을 확인한다
    async function setBaseline() {
        // 처음 확정도 확인 창을 거친다 — 확정 뒤로는 일정을 바꿀 때마다 사유를 받고 '계획 일정 대비 +n일'을 세기 시작한다(사용자 요청)
        if (!P.baselineAt) {
            var first = P.version;
            App.sheet({
                title: '계획 일정 확정',
                primary: '확정',
                html: '<div class="form-note" data-baseline-ends>' + icon('pin') + '<span>지금 목표 종료 <b>' + esc(P.endTarget || '미정') + '</b> · 단계 ' + P.stages.length +
                    '개 · 작업 ' + allWorks().length + '개의 목표 일정을 계획 일정으로 저장</span></div>' +
                    '<ul class="help-list" data-baseline-after><li>확정 후 일정 변경 시 사유 입력 필요</li><li>계획 일정 대비 밀린 일수 표시 시작</li>' +
                    '<li>확정 전에는 사유 없이 변경</li></ul>',
                onConflict: function () {
                    first = P.version;
                    return '다른 사용자가 과제를 바꿈. 확인 후 다시 확정';
                },
                onSubmit: async function () {
                    await api('Baseline', { id: P.id, version: first });
                    App.toast('계획 일정 확정 완료');
                }
            });
            return;
        }
        var opened = P.version;
        App.sheet({
            title: '계획 일정 다시 확정',
            primary: '다시 확정',
            html: '<p class="form-warn">' + icon('alert') + '<span>계획 일정을 덮어씀. 밀린 일수가 0 이 되고 되돌릴 수 없음</span></p>' +
                '<div class="form-note" data-baseline-ends>' + icon('pin') + '<span>계획 일정 목표 종료 <b>' + esc(P.baselineEnd || '미정') + '</b> → 지금 목표 종료 <b>' + esc(P.endTarget || '미정') + '</b>' +
                (P.slipDays ? ' (' + signed(P.slipDays) + '일)' : '') + '</span></div>' +
                field('reason', '사유' + helpQ('baseline', '계획 일정과 차수'), '<textarea name="reason" rows="2" maxlength="' + LIM.reason + '" required placeholder="사유"></textarea>'),
            // 다른 사람이 과제를 바꿨으면 최신 일정을 보고 다시 확정하게 한다 (api 가 P 를 최신으로 바꿔 둔다)
            onConflict: function (form) {
                opened = P.version;
                form.querySelector('[data-baseline-ends] span').innerHTML = '계획 일정 목표 종료 <b>' + esc(P.baselineEnd || '미정') + '</b> → 지금 목표 종료 <b>' +
                    esc(P.endTarget || '미정') + '</b>' + (P.slipDays ? ' (' + signed(P.slipDays) + '일)' : '');
                return '다른 사용자가 과제를 바꿈. 확인 후 다시 확정';
            },
            onSubmit: async function (form) {
                await api('Baseline', { id: P.id, reason: form.elements.reason.value, version: opened });
                App.toast('계획 일정 재확정 완료');
            }
        });
    }

    // 과제 삭제 = 휴지통으로 보내기. 보관 기간 안에는 관리 > 휴지통에서 되살릴 수 있다. 사유는 선택(휴지통 목록·활동에 남는다)
    function deleteProject() {
        var opened = P.version;
        App.sheet({
            title: '과제 삭제',
            primary: '휴지통으로 보내기',
            html: '<p class="form-warn">' + icon('trash') + '<span>"' + esc(P.title) + '" 과제를 휴지통으로 보냄. 목록·대시보드·보고에서 빠지고, ' +
                '보관 기간 안에는 관리 &gt; 휴지통에서 되살릴 수 있음</span></p>' +
                field('reason', '사유', '<textarea name="reason" rows="2" maxlength="' + LIM.reason + '" placeholder="사유"></textarea>', true),
            onSubmit: async function (form) {
                try {
                    var r = await App.post(detailUrl('Delete'), { id: P.id, reason: form.elements.reason.value, version: opened });
                    window.location.href = r.redirect || App.url('/Projects');
                } catch (err) {
                    if (err.data && err.data.conflict) {
                        await reload();
                        opened = P.version;
                        throw new Error('다른 사용자가 과제를 바꿈. 확인 후 다시 삭제');
                    }
                    throw err;
                }
            }
        });
    }

    // ── 이벤트 ──────────────────────────────────────────────────────
    var TABS = ['schedule', 'info', 'files', 'activity'];

    // 탭은 주소 해시(#info·#files·#activity)로 남긴다 — 새로 고치거나 주소를 보내도 같은 탭이 열린다.
    // 기록을 쌓지 않고(replaceState) 바꿔 브라우저 뒤로 가기는 그대로 이전 화면으로 간다
    // keepHash: 딥링크(#a123)로 연 경우 — 주소를 #activity 로 바꾸지 않는다
    function selectTab(name, keepHash) {
        if (TABS.indexOf(name) < 0) return;
        tab = name;
        document.querySelectorAll('.tabs [data-tab]').forEach(function (x) {
            var on = x.dataset.tab === tab;
            x.classList.toggle('on', on);
            x.setAttribute('aria-selected', on ? 'true' : 'false');
        });
        TABS.forEach(function (t) { $('tab-' + t).hidden = t !== tab; });
        if (tab === 'schedule') renderSchedule(true);
        var hash = tab === 'schedule' ? '' : '#' + tab;
        if (!keepHash && window.location.hash !== hash) history.replaceState(history.state, '', window.location.pathname + window.location.search + hash);
    }
    document.querySelectorAll('.tabs [data-tab]').forEach(function (b) {
        b.addEventListener('click', function () { selectTab(b.dataset.tab); });
    });
    window.addEventListener('hashchange', function () {
        var h = window.location.hash.slice(1);
        var act = /^a(\d+)$/.exec(h);
        if (act) goToActivity(+act[1]);
        else if (TABS.indexOf(h) >= 0) selectTab(h);
    });

    document.querySelectorAll('#view-mode [data-view]').forEach(function (b) {
        b.addEventListener('click', async function () {
            if (b.dataset.view === view) return;
            // 표에서 고친 내용을 저장하지 않고 다른 보기로 가면 버린다
            if (view === 'table' && TableEdit.dirty()) {
                if (!(await App.confirm({ title: '표 편집 나가기', message: '저장하지 않은 변경 버림', verb: '버리기' }))) return;
                TableEdit.discard();
            }
            view = b.dataset.view;
            App.pref.set('detail.view', view);
            renderSchedule(false);
        });
    });

    document.querySelectorAll('#zoom [data-zoom]').forEach(function (b) {
        b.addEventListener('click', function () {
            zoom = b.dataset.zoom;
            App.pref.set('detail.zoom', zoom);
            renderSchedule(false);
        });
    });

    $('show-baseline').addEventListener('click', function () {
        showBaseline = !showBaseline;
        App.pref.set('detail.baseline', showBaseline ? '1' : '0');
        renderSchedule(true);
    });
    $('show-links').addEventListener('click', function () {
        showLinks = !showLinks;
        App.pref.set('detail.links', showLinks ? '1' : '0');
        renderSchedule(true);
    });

    $('go-today').addEventListener('click', function () { if (gantt) gantt.scrollToToday(); });
    $('add-stage').addEventListener('click', function () { if (view === 'table') TableEdit.addStage(); else openStageSheet(null); });
    document.querySelectorAll('#stage-sort [data-sort]').forEach(function (b) {
        b.addEventListener('click', function () { sortStages(b.dataset.sort); });
    });
    $('replan').addEventListener('click', openReplanSheet);
    // 단계 일정 표: 모든 단계의 목표일·완료일을 한 시트에서 고친다 (schedule.js)
    $('edit-schedule').addEventListener('click', function () {
        StageSchedule.open({
            project: function () { return P; }, api: api, previewUrl: detailUrl('SchedulePreview'), mergeField: mergeField, conflict: CONFLICT,
            userToday: userToday
        });
    });
    $('add-work').addEventListener('click', function () {
        if (view === 'table') { TableEdit.addWork(); return; }
        var current = P.stages.filter(function (s) { return !s.completedDate; })[0] || P.stages[P.stages.length - 1];
        openWorkSheet(null, current ? current.id : null);
    });

    document.getElementById('detail').addEventListener('click', function (e) {
        var t;
        if ((t = e.target.closest('#stepper [data-stage], #schedule-list [data-stage]'))) openStageSheet(stageById(+t.dataset.stage));
        else if ((t = e.target.closest('#schedule-list [data-work]'))) openWorkSheet(workById(+t.dataset.work));
        else if ((t = e.target.closest('[data-add-work]'))) openWorkSheet(null, +t.dataset.addWork);
        else if ((t = e.target.closest('[data-add-works]'))) openWorksPaste(stageById(+t.dataset.addWorks));
        else if ((t = e.target.closest('[data-preview]'))) previewFile(+t.dataset.preview);
        else if ((t = e.target.closest('[data-delete-file]'))) deleteFile(+t.dataset.deleteFile);
        else if (e.target.closest('#btn-state')) openStateSheet();
        else if (e.target.closest('#btn-drop')) openStateSheet('dropped');
        else if (e.target.closest('#btn-clone')) openCloneSheet();
        else if (e.target.closest('#btn-baseline')) setBaseline();
        else if (e.target.closest('#btn-delete, #btn-delete-top')) deleteProject();
    });

    // 계획 일정 비교 차수 고르기 → 그 차수 기준으로 다시 받아 그린다(간트 계획 일정 막대·'+n일'이 함께 바뀐다)
    $('tab-info').addEventListener('change', function (e) {
        if (e.target.id !== 'baseline-compare') return;
        var prev = compare;
        compare = e.target.value ? +e.target.value : null;
        reload().catch(function (err) { compare = prev; App.toast(err.message, 'error'); });
    });

    // 활동 탭의 진행 내용: 쓰던 글은 이 탭(sessionStorage)에 임시 저장하고, 다시 열면 복원을 제안한다
    var commentKey = 'comment.' + P.id;
    var commentTimer = null;
    $('comment-text').addEventListener('input', function () {
        clearTimeout(commentTimer);
        commentTimer = setTimeout(function () { App.draft.set(commentKey, $('comment-text').value.trim() ? $('comment-text').value : null); }, 300);
    });
    (function offerCommentDraft() {
        var saved = App.draft.get(commentKey);
        if (typeof saved !== 'string' || !saved.trim()) return;
        var note = document.createElement('div');
        note.className = 'form-note draft-note';
        note.innerHTML = icon('edit') + '<span>저장하지 않은 진행 내용 있음</span><span class="spacer"></span>' +
            '<button type="button" class="btn small" data-draft-restore>복원</button>' +
            '<button type="button" class="btn small ghost" data-draft-drop>버리기</button>';
        $('comment-form').insertBefore(note, $('comment-form').firstChild);
        note.querySelector('[data-draft-restore]').addEventListener('click', function () {
            $('comment-text').value = saved;
            note.remove();
            $('comment-text').focus();
        });
        note.querySelector('[data-draft-drop]').addEventListener('click', function () {
            App.draft.clear(commentKey);
            note.remove();
        });
    })();

    $('feed-more').addEventListener('click', moreFeed);

    // 활동 조건: 종류 칩·단계·검색(입력을 멈추면 조회)
    document.querySelectorAll('#feed-filters [data-kind]').forEach(function (b) {
        b.addEventListener('click', function () {
            feedFilter.kind = b.dataset.kind;
            document.querySelectorAll('#feed-filters [data-kind]').forEach(function (x) { x.setAttribute('aria-pressed', x === b ? 'true' : 'false'); });
            if (filtering()) loadFiltered(); else renderFeed();
        });
    });
    $('feed-stage').addEventListener('change', function () {
        feedFilter.stageId = $('feed-stage').value;
        if (filtering()) loadFiltered(); else renderFeed();
    });
    var qTimer = null;
    $('feed-q').addEventListener('input', function () {
        clearTimeout(qTimer);
        qTimer = setTimeout(function () {
            var q = $('feed-q').value.trim();
            if (q === feedFilter.q) return;
            feedFilter.q = q;
            if (filtering()) loadFiltered(); else renderFeed();
        }, 300);
    });

    // 활동 목록 안의 단추: 댓글 수정·지우기, '해당 댓글 보기'
    $('feed').addEventListener('click', function (e) {
        var t;
        if ((t = e.target.closest('[data-edit-comment]'))) { var a = activityById(+t.dataset.editComment); if (a) openCommentEdit(a); }
        else if ((t = e.target.closest('[data-delete-comment]'))) { var d = activityById(+t.dataset.deleteComment); if (d) deleteComment(d); }
        else if ((t = e.target.closest('[data-goto]'))) { e.preventDefault(); goToActivity(+t.dataset.goto); }
    });

    // 진행 내용의 알릴 사람(멘션)
    var commentMentions = Collab.mentions($('comment-mentions'), $('comment-text'), people);
    bindImageInsert($('comment-text'), $('comment-image'), null, function (m) { App.toast(m, 'error'); });

    $('comment-form').addEventListener('submit', function (e) {
        e.preventDefault();
        var box = $('comment-text');
        // 처리 중에는 다시 누르지 못하게 잠근다 (같은 글이 두 번 등록되지 않게)
        App.busy($('comment-btn'), async function () {
            try {
                await api('Comment', { projectId: P.id, text: box.value, mentions: commentMentions.ids() });
                commentMentions.reset();
                box.value = '';
                clearTimeout(commentTimer);
                App.draft.clear(commentKey);
                App.toast('등록 완료');
            } catch (err) { App.toast(err.message, 'error'); }
        });
    });

    $('upload-form').addEventListener('submit', async function (e) {
        e.preventDefault();
        var input = $('file-input');
        var file = input.files && input.files[0];
        if (!file) { App.toast('파일 선택', 'error'); return; }
        // 서버에 보내기 전에 걸러 헛걸음을 줄인다 (서버도 같은 검사를 한다)
        var dot = file.name.lastIndexOf('.');
        var ext = dot >= 0 ? file.name.slice(dot).toLowerCase() : '';
        if (data.upload.extensions.indexOf(ext) < 0) { App.toast('올릴 수 없는 형식(' + (ext || '확장자 없음') + ')', 'error'); return; }
        if (file.size > data.upload.maxBytes) { App.toast('파일은 ' + data.upload.maxMB + 'MB 이하만 올릴 수 있음', 'error'); return; }

        var btn = $('upload-btn');
        var label = btn.innerHTML;
        btn.disabled = true;
        btn.innerHTML = '<span class="spinner"></span>올리는 중…';
        try {
            var form = new FormData();
            form.append('projectId', P.id);
            if ($('file-stage').value) form.append('stageId', $('file-stage').value);
            form.append('file', file);
            await change(App.upload(App.url('/Projects/Files?handler=Upload') + compareQuery(), form));
            input.value = '';
            App.toast('업로드 완료');
        } catch (err) {
            App.toast(err.message, 'error');
        } finally {
            btn.disabled = false;
            btn.innerHTML = label;
        }
    });

    // 담당자 자동완성 목록
    var dl = document.createElement('datalist');
    dl.id = 'dl-users';
    dl.innerHTML = (data.users || []).map(function (n) { return '<option value="' + esc(n) + '"></option>'; }).join('');
    document.body.appendChild(dl);

    var timer = null;
    var lastWidth = window.innerWidth;
    window.addEventListener('resize', function () {
        if (window.innerWidth === lastWidth) return;
        lastWidth = window.innerWidth;
        clearTimeout(timer);
        timer = setTimeout(function () { if (view === 'gantt') renderSchedule(true); }, 150);
    });

    // ── 뒤로: 목록에서 들어왔으면 브라우저 뒤로 가기로 돌아가 목록의 필터·검색을 지킨다 ──
    // (수정 화면에서 저장하고 온 경우 등은 그대로 목록 주소로 간다 — 뒤로 가면 수정 화면이 다시 나오므로)
    $('back-link').addEventListener('click', function (e) {
        if (e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
        var from;
        try { from = new URL(document.referrer); } catch (x) { return; }
        var list = new URL($('back-link').href, window.location.href);
        if (from.origin !== window.location.origin || history.length < 2) return;
        if (from.pathname !== list.pathname && from.pathname !== list.pathname + '/Index') return;
        e.preventDefault();
        history.back();
    });

    // ── '다른 사용자가 이 과제를 바꿈' 띠 ──
    // 1분마다 서버 버전을 물을 때(App.onPoll) 이 과제의 마지막 변경 시각만 함께 묻는다. 화면이 가진 것보다 새것이면 알리고,
    // 입력 중일 수 있으므로 저절로 새로 고치지 않는다. 내 저장은 응답의 최신 과제로 시각을 맞추므로 띠가 뜨지 않는다
    var bannerKind = '';
    function showBanner(kind) {
        var el = $('change-banner');
        if (kind === bannerKind) return;
        bannerKind = kind;
        el.classList.toggle('alarm', kind === 'deleted');
        if (kind === 'changed') {
            el.innerHTML = icon('refresh') + '<span>다른 사용자가 이 과제를 바꿈</span>' +
                '<button type="button" class="btn small" data-banner-refresh>새로고침</button>';
            el.querySelector('[data-banner-refresh]').addEventListener('click', function () {
                reload().catch(function (err) {
                    if (err.status === 404) showBanner('deleted'); else App.toast(err.message, 'error');
                });
            });
        } else if (kind === 'deleted') {
            el.innerHTML = icon('alert') + '<span>다른 사용자가 삭제한 과제</span>' +
                '<a class="btn small" href="' + App.url('/Projects') + '">과제 목록</a>';
        } else {
            el.innerHTML = '';
        }
        el.hidden = !kind;
    }
    function clearBanner() { if (bannerKind === 'changed') showBanner(''); }

    App.onPoll(function () {
        if (pending > 0 || bannerKind === 'deleted') return;
        App.poll(detailUrl('Stamp') + '&id=' + P.id).then(function (r) {
            // 묻는 사이에 내가 저장했으면 응답이 화면보다 옛것일 수 있다 — 화면보다 새로울 때만 알린다
            if (pending > 0 || !r.updatedAt || !P.updatedAt) return;
            if (Date.parse(r.updatedAt) > Date.parse(P.updatedAt)) showBanner('changed');
        }, function (err) {
            if (err.status === 404) showBanner('deleted');
        });
    });

    // 날짜가 바뀌면(자정을 넘겨 열어 둔 화면, 절전 뒤) 지연·오늘 선이 새 날짜 기준이 되도록 최신 과제를 다시 읽는다
    App.onToday(function (day) {
        if (day === today) return;
        today = day;
        reload().catch(function () { renderAll(true); });
    });

    // ── 인쇄: 간트는 월 배율로 전체 일정을 종이 한 폭에 담고, 끝나면 원래 배율로 되돌린다 ──
    var PRINT_WIDTH = 1000;     // A4 가로(여백 10mm)의 인쇄 폭(px, 96dpi 기준 약 1047px)보다 조금 작게
    App.onPrint(function () {
        if (tab === 'schedule' && view === 'gantt') renderGantt(false, true);
    }, function () {
        if (tab === 'schedule') renderSchedule(true);
    });

    renderAll(false);

    // '내 할 일' 등에서 #w123 으로 들어오면 그 작업의 편집 창을 바로 연다. 연 뒤에는 주소에서 지워
    // 새로 고칠 때 창이 다시 뜨지 않게 한다. #info·#files·#activity 는 그 탭을 연다
    // #a123(알림·새 소식에서)은 활동 탭에서 그 활동을 찾아 강조한다 — 주소는 그대로 둬 다시 고쳐도 같은 곳을 보인다
    var hash = /^#w(\d+)$/.exec(window.location.hash || '');
    var actHash = /^#a(\d+)$/.exec(window.location.hash || '');
    if (hash) {
        history.replaceState(history.state, '', window.location.pathname + window.location.search);
        var target = workById(+hash[1]);
        if (target) openWorkSheet(target);
    } else if (actHash) {
        goToActivity(+actHash[1]);
    } else if (window.location.hash === '#delete') {
        // 수정 화면의 '삭제'에서 왔다 — 주소에서 지워 새로 고칠 때 시트가 다시 뜨지 않게 한다
        history.replaceState(history.state, '', window.location.pathname + window.location.search);
        if (P.canDelete) deleteProject();
    } else if (TABS.indexOf(window.location.hash.slice(1)) > 0) {
        selectTab(window.location.hash.slice(1));
    }
})();
