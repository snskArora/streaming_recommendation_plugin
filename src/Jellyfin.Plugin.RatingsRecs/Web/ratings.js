/*
 * Rate & Recommend - web client.
 * Replaces the Favorites heart with a 4-level rating selector (docs/DESIGN.md, sections 7.1-7.2), on item pages and
 * on posters, and draws the home rows, the "For you" page and the taste quiz.
 * No dependencies, no build step. Served by the plugin with a `window.RatingsRecsBootstrap` prelude.
 *
 * Safety rules: the heart is hidden, never removed; nothing here may throw into jellyfin-web;
 * if no heart is found the page is left untouched and a note is written to the console.
 */
(function () {
    'use strict';

    if (window.__ratingsRecs) {
        return;
    }

    var BOOT = window.RatingsRecsBootstrap || {};
    var LOG_PREFIX = '[RatingsRecs]';
    var PREFS_TTL_MS = 60000;
    // Ratings changed on another device show up after this long (badges), or at once on the item page.
    var RATINGS_TTL_MS = 5 * 60000;
    var LEVELS = [
        { value: -3, cls: 'hate', icon: 'down2' },
        { value: -1, cls: 'watchable', icon: 'neutral' },
        { value: 1, cls: 'good', icon: 'up' },
        { value: 3, cls: 'amazing', icon: 'up2' }
    ];
    // Monochrome outline thumb drawn with a thick stroke (no fill, no colours): readable down to badge size,
    // also when two are drawn side by side ("Hate it" / "Amazing").
    var THUMB_UP = 'M7.5 10.5l3.4-6.6c.2-.5.7-.8 1.2-.8 1.2 0 2.1 1.1 1.9 2.3L13.6 9h5.3c1.3 0 2.2 1.2 1.9 2.5l-1.5 6.3c-.3 1.3-1.4 2.2-2.7 2.2H7.5zM3.2 10.5h4.3V20H3.2z';

    // A card with a tick and a line: the taste quiz.
    var QUIZ_ICON = 'M5 4h14v16H5zM8.5 9.5l1.6 1.6 3.2-3.4M8.5 15.5h7';
    var NEUTRAL_FACE = 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM8.8 9.6v.4M15.2 9.6v.4M8.5 15h7';

    /*
     * DOM adapters. Verified on 10.11.11 (Legacy) and 12.4 (Legacy and Modern): the item detail page and the
     * cards are still rendered by the legacy controllers in both layouts, so the first selectors match in all
     * three; the following ones are fallbacks for future markup changes. The layouts differ in the chrome
     * (header, drawer), which matters for the menu entry added in a later milestone.
     */
    var ADAPTERS = [
        {
            name: 'modern',
            detect: function () { return !!document.querySelector('.MuiAppBar-root'); },
            pageRoot: ['.mainAnimatedPages .page:not(.hide)', '#reactRoot .page:not(.hide)', '.page:not(.hide)'],
            detailHeart: [
                '.mainDetailButtons button[is="emby-ratingbutton"]',
                '.mainDetailButtons .btnUserRating',
                '.detailButtons button[data-isfavorite]',
                '.itemDetailPage button[data-isfavorite]'
            ],
            cardHeart: [
                '.cardOverlayButton-br button[is="emby-ratingbutton"]',
                '.card button[is="emby-ratingbutton"]',
                '.card button[data-isfavorite]'
            ]
        },
        {
            name: 'legacy',
            detect: function () { return !!document.querySelector('.skinHeader, .mainDrawer'); },
            pageRoot: ['.mainAnimatedPages .page:not(.hide)', '.page:not(.hide)'],
            detailHeart: [
                '.mainDetailButtons button[is="emby-ratingbutton"]',
                '.mainDetailButtons .btnUserRating',
                '.detailPagePrimaryContainer button[data-isfavorite]',
                '.itemDetailPage button[data-isfavorite]'
            ],
            cardHeart: [
                '.cardOverlayButton-br button[is="emby-ratingbutton"]',
                '.card button[is="emby-ratingbutton"]',
                '.card button[data-isfavorite]'
            ]
        }
    ];

    var state = {
        userId: null,
        ratings: {},
        ratingsAt: 0,
        types: {},
        pending: {},
        seq: {},
        missingNoted: {},
        widgetCounter: 0,
        openWidget: null,
        // Requests that ended empty, still computing or failed: not repeated on every DOM change (TV clocks change the
        // DOM every second). Key -> time before which it is not requested again; cleared on viewshow.
        waitUntil: {},
        retries: {}
    };

    function waiting(key) {
        return (state.waitUntil[key] || 0) > Date.now();
    }

    // done: true = final (empty result), false = try again later (computing, error): after 5 s, then every 30 s.
    function settle(key, done) {
        if (done) {
            state.waitUntil[key] = Infinity;
            return;
        }

        var delay = state.retries[key] ? 30000 : 5000;
        state.retries[key] = (state.retries[key] || 0) + 1;
        state.waitUntil[key] = Date.now() + delay;
        setTimeout(schedule, delay + 50);
    }
    var hoverCapable = !!(window.matchMedia && window.matchMedia('(hover: hover) and (pointer: fine)').matches);

    function log() {
        try {
            var args = Array.prototype.slice.call(arguments);
            args.unshift(LOG_PREFIX);
            console.info.apply(console, args);
        } catch (e) {
            /* ignore */
        }
    }

    // Ids come from the page (data-id, URL): anything that is not a Jellyfin GUID is ignored, so markup inside an
    // item overview can never reach a request URL (docs/REVIEW.md WEB-1).
    function normId(id) {
        var value = String(id || '').replace(/-/g, '').toLowerCase();
        return /^[0-9a-f]{32}$/.test(value) ? value : '';
    }

    /* ---------- i18n ---------- */

    function language() {
        var raw = document.documentElement.getAttribute('lang') || navigator.language || 'en';
        var code = raw.toLowerCase().slice(0, 2);
        return BOOT.strings && BOOT.strings[code] ? code : 'en';
    }

    function t(key, args) {
        var strings = BOOT.strings || {};
        var text = (strings[language()] || {})[key] || (strings.en || {})[key] || key;
        if (args === undefined) {
            return text;
        }

        var list = Array.isArray(args) ? args : [args];
        return text.replace(/\{(\d)\}/g, function (match, index) {
            var value = list[Number(index)];
            return value === undefined || value === null ? '' : String(value);
        });
    }

    function levelNameForValue(value) {
        // Profile values may be customised: name the closest canonical level.
        if (value >= 2) {
            return levelName(3);
        }

        return value > 0 ? levelName(1) : (value <= -2 ? levelName(-3) : levelName(-1));
    }

    function levelName(value) {
        var custom = BOOT.levelNames && BOOT.levelNames[String(value)];
        return custom || t('level.' + value);
    }

    function levelOf(value) {
        for (var i = 0; i < LEVELS.length; i++) {
            if (LEVELS[i].value === value) {
                return LEVELS[i];
            }
        }

        return null;
    }

    /* ---------- API ---------- */

    function apiClient() {
        return window.ApiClient || null;
    }

    function ready() {
        var client = apiClient();
        try {
            return !!(client && client.accessToken && client.accessToken() && client.getCurrentUserId && client.getCurrentUserId());
        } catch (e) {
            return false;
        }
    }

    function signedInUser() {
        var client = apiClient();
        try {
            return client ? normId(client.getCurrentUserId()) : '';
        } catch (e) {
            return '';
        }
    }

    // An answer that arrives after another account signed in on the same page belongs to the account that asked.
    function otherAccount(err) {
        return !!(err && err.otherAccount);
    }

    function request(method, path, body) {
        var client = apiClient();
        if (!client) {
            return Promise.reject(new Error('ApiClient not available'));
        }

        var asker = signedInUser();
        var headers = { 'Authorization': 'MediaBrowser Token="' + client.accessToken() + '"' };
        var init = { method: method, headers: headers };
        if (body !== undefined) {
            headers['Content-Type'] = 'application/json';
            init.body = JSON.stringify(body);
        }

        return fetch(client.getUrl('RatingsRecs/' + path), init).then(function (response) {
            if (signedInUser() !== asker) {
                var stale = new Error('another account signed in');
                stale.otherAccount = true;
                throw stale;
            }

            if (!response.ok) {
                throw new Error('HTTP ' + response.status);
            }

            return response.status === 204 ? null : response.json();
        });
    }

    function checkUser() {
        var client = apiClient();
        var current = client ? normId(client.getCurrentUserId()) : null;
        if (current !== state.userId) {
            state.userId = current;
            state.homeTypes = null;
            // Another account signed in on the same page: its quiz is checked afresh, and a dialog left open goes.
            quiz.checked = false;
            quiz.loading = false;
            if (quiz.open) {
                closeQuiz();
            }

            state.ratings = {};
            state.pending = {};
            state.prefs = null;
            state.prefsLoadedAt = 0;
            // What was asked, found empty or refused for the other account says nothing about this one.
            state.waitUntil = {};
            state.retries = {};
            scopeChecks = {};
        }
    }

    /* ---------- series rating mode (docs/DESIGN.md section 4.1) ---------- */

    function seriesMode() {
        return (state.prefs && state.prefs.seriesMode) || 'Series';
    }

    function isRateable(type) {
        var mode = seriesMode();
        if (type === 'Movie') {
            return true;
        }

        if (type === 'Series') {
            return mode !== 'Season';
        }

        if (type === 'Season') {
            return mode !== 'Series';
        }

        return false;
    }

    function loadPrefs() {
        if (state.prefsLoading) {
            return state.prefsLoading;
        }

        state.prefsLoading = request('GET', 'Preferences').then(function (prefs) {
            var changed = state.prefs && state.prefs.seriesMode !== prefs.seriesMode;
            state.prefs = prefs;
            state.prefsLoadedAt = Date.now();
            state.prefsLoading = null;
            if (changed) {
                resetAll();
            }

            return prefs;
        }, function (err) {
            state.prefsLoading = null;
            if (otherAccount(err)) {
                return state.prefs;
            }

            // Fall back to the whole-series behaviour, retry later.
            state.prefs = state.prefs || { seriesMode: 'Series' };
            state.prefsLoadedAt = Date.now();
            log('could not read preferences:', err && err.message);
            return state.prefs;
        });
        return state.prefsLoading;
    }

    function resetAll() {
        // The mode changed: give every heart back and redraw with the new rules.
        var widgets = document.querySelectorAll('.rr-rating:not(.rr-card-rating)');
        for (var i = 0; i < widgets.length; i++) {
            widgets[i].parentNode.removeChild(widgets[i]);
        }

        var hearts = document.querySelectorAll('[data-rr-item]');
        for (var j = 0; j < hearts.length; j++) {
            if (!hearts[j].classList.contains('rr-rating')) {
                hearts[j].classList.remove('rr-hidden-heart');
                hearts[j].removeAttribute('data-rr-item');
                hearts[j].removeAttribute('data-rr-skip');
            }
        }

        var copies = document.querySelectorAll('.rr-copy-wrap');
        for (var k = 0; k < copies.length; k++) {
            copies[k].parentNode.removeChild(copies[k]);
        }

        // Cards: rateable types depend on the mode too.
        var hidden = document.querySelectorAll('.card .rr-hidden-heart');
        for (var m = 0; m < hidden.length; m++) {
            hidden[m].classList.remove('rr-hidden-heart');
        }

        var badges = document.querySelectorAll('.rr-badge');
        for (var n = 0; n < badges.length; n++) {
            badges[n].parentNode.removeChild(badges[n]);
        }

        var cards = document.querySelectorAll('[data-rr-card]');
        for (var p = 0; p < cards.length; p++) {
            cards[p].removeAttribute('data-rr-card');
        }

        schedule();
    }

    var queue = {};
    var queueTimer = null;

    function loadRatings(ids) {
        ids.forEach(function (id) {
            if (!Object.prototype.hasOwnProperty.call(state.ratings, id) && !state.pending[id] && !waiting('r:' + id)) {
                state.pending[id] = true;
                queue[id] = true;
            }
        });
        if (!queueTimer) {
            queueTimer = setTimeout(flushQueue, 40);
        }
    }

    function flushQueue() {
        queueTimer = null;
        var ids = Object.keys(queue);
        queue = {};
        while (ids.length) {
            fetchBatch(ids.splice(0, 100));
        }
    }

    function fetchBatch(batch) {
        request('GET', 'Ratings?itemIds=' + batch.join(',')).then(function (list) {
            batch.forEach(function (id) {
                delete state.pending[id];
                if (!Object.prototype.hasOwnProperty.call(state.ratings, id)) {
                    state.ratings[id] = null;
                }
            });
            (list || []).forEach(function (rating) {
                // false = outside the libraries the plugin works in: no widget, no badge, the heart stays.
                state.ratings[normId(rating.itemId)] = rating.inScope === false ? false : rating.value;
            });
            batch.forEach(refreshItem);
            schedule();
        }, function (err) {
            var failed = !otherAccount(err);
            batch.forEach(function (id) {
                delete state.pending[id];
                if (failed) {
                    state.waitUntil['r:' + id] = Date.now() + 60000;
                }
            });
            if (failed) {
                log('could not load ratings:', err && err.message);
            }
        });
    }

    // One question per item at a time: the item page asks for its selector and for its "Similar" row together.
    var scopeChecks = {};

    function inScope(id) {
        if (Object.prototype.hasOwnProperty.call(state.ratings, id)) {
            return Promise.resolve(state.ratings[id] !== false);
        }

        if (scopeChecks[id]) {
            return scopeChecks[id];
        }

        var check = request('GET', 'Ratings?itemIds=' + id).then(function (list) {
            var found = (list || [])[0];
            if (!Object.prototype.hasOwnProperty.call(state.ratings, id)) {
                state.ratings[id] = found ? (found.inScope === false ? false : found.value) : null;
            }

            return state.ratings[id] !== false;
        }, function () {
            return true;
        }).then(function (ok) {
            if (scopeChecks[id] === check) {
                delete scopeChecks[id];
            }

            return ok;
        });
        scopeChecks[id] = check;
        return check;
    }

    function getItemType(id) {
        if (state.types[id]) {
            return Promise.resolve(state.types[id]);
        }

        var client = apiClient();
        return client.getItem(client.getCurrentUserId(), id).then(function (item) {
            state.types[id] = item && item.Type;
            return state.types[id];
        });
    }

    /* ---------- rendering ---------- */

    function svg(path, down) {
        return '<svg class="rr-icon' + (down ? ' rr-down' : '') + '" viewBox="0 0 24 24" aria-hidden="true" focusable="false">'
            + '<path fill="none" stroke="currentColor" stroke-width="2.3" stroke-linejoin="round" stroke-linecap="round" d="' + path + '"/></svg>';
    }

    function icon(kind) {
        switch (kind) {
            case 'up': return svg(THUMB_UP, false);
            case 'down': return svg(THUMB_UP, true);
            case 'neutral': return svg(NEUTRAL_FACE, false);
            case 'up2': return '<span class="rr-double">' + svg(THUMB_UP, false) + svg(THUMB_UP, false) + '</span>';
            case 'down2': return '<span class="rr-double">' + svg(THUMB_UP, true) + svg(THUMB_UP, true) + '</span>';
            default: return '<span class="rr-empty">' + svg(THUMB_UP, false) + '</span>';
        }
    }

    function cleanClassName(className) {
        return String(className || '')
            .split(/\s+/)
            .filter(function (c) {
                // 'hide' is set by jellyfin-web on the heart while the item loads: never copy it.
                return c && c !== 'btnUserRating' && c !== 'itemAction' && c !== 'hide' && c.indexOf('rr-') !== 0 && c.indexOf('ratingbutton') !== 0;
            })
            .join(' ');
    }

    function createWidget(itemId, heart) {
        var id = 'rr-bar-' + (++state.widgetCounter);
        var root = document.createElement('div');
        root.className = 'rr-rating';
        root.setAttribute('data-rr-item', itemId);

        var toggle = document.createElement('button');
        toggle.type = 'button';
        toggle.className = cleanClassName(heart.className) + ' rr-toggle';
        // A disclosure button (aria-expanded + aria-controls): aria-haspopup would announce a menu (docs/REVIEW.md A11Y-2).
        toggle.setAttribute('aria-expanded', 'false');
        toggle.setAttribute('aria-controls', id);

        var bar = document.createElement('div');
        bar.id = id;
        bar.className = 'rr-bar';
        bar.setAttribute('role', 'radiogroup');
        bar.setAttribute('aria-label', t('ratingGroup'));
        bar.setAttribute('aria-describedby', id + '-hint');
        bar.hidden = true;
        var hint = document.createElement('span');
        hint.id = id + '-hint';
        hint.className = 'rr-sr-only';
        hint.textContent = t('removeHint');
        bar.appendChild(hint);
        LEVELS.forEach(function (level) {
            var button = document.createElement('button');
            button.type = 'button';
            button.className = 'rr-level rr-' + level.cls;
            button.setAttribute('role', 'radio');
            button.setAttribute('aria-checked', 'false');
            button.setAttribute('data-value', String(level.value));
            button.setAttribute('aria-label', levelName(level.value));
            button.title = levelName(level.value);
            button.tabIndex = -1;
            button.innerHTML = icon(level.icon) + '<span class="rr-label"></span>';
            button.querySelector('.rr-label').textContent = levelName(level.value);
            bar.appendChild(button);
        });

        root.appendChild(toggle);
        root.appendChild(bar);
        root.__rrBar = bar;
        bar.__rrRoot = root;
        wire(root, toggle, bar, itemId);
        render(root);
        return root;
    }

    function render(root) {
        var itemId = root.getAttribute('data-rr-item');
        var value = state.ratings[itemId];
        var level = levelOf(value);
        var toggle = root.querySelector('.rr-toggle');
        var label = level ? t('currentRating', levelName(value)) : (Object.prototype.hasOwnProperty.call(state.ratings, itemId) ? t('notRated') : t('rate'));
        toggle.innerHTML = icon(level ? level.icon : 'empty');
        toggle.title = label;
        toggle.setAttribute('aria-label', label);
        LEVELS.forEach(function (l) { toggle.classList.remove('rr-val-' + l.cls); });
        if (level) {
            toggle.classList.add('rr-val-' + level.cls);
        }

        var radios = root.__rrBar.querySelectorAll('.rr-level');
        for (var i = 0; i < radios.length; i++) {
            var checked = Number(radios[i].getAttribute('data-value')) === value;
            radios[i].setAttribute('aria-checked', checked ? 'true' : 'false');
        }
    }

    function refreshItem(itemId) {
        var widgets = document.querySelectorAll('.rr-rating[data-rr-item="' + itemId + '"]');
        for (var i = 0; i < widgets.length; i++) {
            // Only our own widgets: a look-alike element from an item overview has no bar (docs/REVIEW.md WEB-1).
            if (widgets[i].__rrBar) {
                render(widgets[i]);
            }
        }

        var cards = document.querySelectorAll('[data-rr-card="' + itemId + '"]');
        for (var j = 0; j < cards.length; j++) {
            if (state.ratings[itemId] === false) {
                var kept = cards[j].querySelectorAll('.rr-hidden-heart');
                for (var k = 0; k < kept.length; k++) {
                    kept[k].classList.remove('rr-hidden-heart');
                }
            }

            renderBadge(cards[j]);
        }
    }

    /*
     * The badge sits above jellyfin-web's transparent card link (so that its tooltip shows on hover): a click on it is
     * handed to that link, so it opens the item exactly like a click anywhere else on the card. Inside a link or a
     * button (our own cards, other layouts) the click already reaches it.
     */
    function openCardFromBadge(e) {
        var badge = e.currentTarget;
        if (badge.parentNode && badge.parentNode.closest && badge.parentNode.closest('a[href], button, .itemAction')) {
            return;
        }

        var card = badge.closest ? badge.closest('.card') : null;
        var link = card && (card.querySelector('a.cardImageContainer[href]') || card.querySelector('a[href*="details"]') || card.querySelector('.itemAction[data-action="link"]'));
        if (link) {
            e.preventDefault();
            e.stopPropagation();
            link.click();
        }
    }

    /*
     * Card badge: read-only, top right, only when the item is rated. No popup and no handlers: a click on it is a
     * click on the card, which opens the item as usual. The rating itself is given with the button in the card's hover
     * overlay (attachCard) or on the item's own page.
     */
    function renderBadge(card) {
        var itemId = card.getAttribute('data-rr-card');
        var value = state.ratings[itemId];
        var level = levelOf(value);
        // jellyfin-web cards: in .cardScalable, after the image and the link layer. The image container has
        // `contain: strict` (its own stacking context), so a badge inside it could never get the hover for its tooltip.
        var scalable = card.querySelector('.cardScalable');
        var host = scalable || card.querySelector('.rr-card-image');
        if (!host) {
            return;
        }

        var badge = host.querySelector('.rr-badge');
        if (!level) {
            if (badge) {
                badge.parentNode.removeChild(badge);
            }

            return;
        }

        if (!badge) {
            badge = document.createElement('span');
            badge.className = 'rr-badge';
            badge.setAttribute('role', 'img');
            badge.addEventListener('click', openCardFromBadge);
            host.appendChild(badge);
        }

        if (badge.getAttribute('data-value') !== String(value)) {
            var label = t('currentRating', levelName(value));
            badge.setAttribute('data-value', String(value));
            badge.className = 'rr-badge rr-val-' + level.cls;
            badge.innerHTML = icon(level.icon);
            badge.title = label;
            badge.setAttribute('aria-label', label);
        }

        if (scalable) {
            placeBesideIndicators(card, scalable, badge);
        }
    }

    function placeBesideIndicators(card, scalable, badge) {
        // Top right, to the left of jellyfin-web's own indicators (played check, unplayed count) when there are some.
        var indicators = card.querySelector('.cardIndicators');
        var box = indicators && indicators.children.length ? indicators.getBoundingClientRect() : null;
        if (!box || box.width === 0) {
            badge.style.right = '';
            badge.style.top = '';
            return;
        }

        var outer = scalable.getBoundingClientRect();
        var right = Math.round(outer.right - box.left + 4) + 'px';
        var top = Math.round(box.top - outer.top + ((box.height - badge.offsetHeight) / 2)) + 'px';
        if (badge.style.right !== right) {
            badge.style.right = right;
        }

        if (badge.style.top !== top) {
            badge.style.top = top;
        }
    }

    /* ---------- open / close ---------- */

    function positionBar(root) {
        var bar = root.__rrBar;
        var rect = root.querySelector('.rr-toggle').getBoundingClientRect();
        var width = bar.offsetWidth;
        var height = bar.offsetHeight;
        var left = Math.min(Math.max(8, rect.left + rect.width / 2 - width / 2), window.innerWidth - width - 8);
        var top = rect.top - height - 8;
        if (top < 8) {
            top = rect.bottom + 8;
        }

        bar.style.left = Math.round(left) + 'px';
        bar.style.top = Math.round(top) + 'px';
    }

    function open(root, focusRadio) {
        if (state.openWidget && state.openWidget !== root) {
            close(state.openWidget, false);
        }

        var bar = root.__rrBar;
        clearTimeout(root.__rrCloseTimer);
        if (!bar.hidden) {
            return;
        }

        // Rendered in <body> with fixed positioning so cards (overflow, transforms) cannot clip it.
        document.body.appendChild(bar);
        bar.hidden = false;
        positionBar(root);
        root.classList.add('rr-open');
        root.querySelector('.rr-toggle').setAttribute('aria-expanded', 'true');
        state.openWidget = root;

        var radios = bar.querySelectorAll('.rr-level');
        var target = bar.querySelector('.rr-level[aria-checked="true"]') || radios[0];
        for (var i = 0; i < radios.length; i++) {
            radios[i].tabIndex = radios[i] === target ? 0 : -1;
        }

        if (focusRadio) {
            target.focus();
        }
    }

    function close(root, returnFocus) {
        var bar = root.__rrBar;
        clearTimeout(root.__rrCloseTimer);
        if (bar.hidden) {
            return;
        }

        // Moving the bar drops the focus it holds: give it back to the toggle so Tab continues from there.
        var hadFocus = bar.contains(document.activeElement);
        bar.hidden = true;
        root.appendChild(bar);
        root.classList.remove('rr-open');
        var toggle = root.querySelector('.rr-toggle');
        toggle.setAttribute('aria-expanded', 'false');
        if (state.openWidget === root) {
            state.openWidget = null;
        }

        if (returnFocus || hadFocus) {
            toggle.focus();
        }
    }

    function scheduleClose(root) {
        clearTimeout(root.__rrCloseTimer);
        root.__rrCloseTimer = setTimeout(function () { close(root, false); }, 300);
    }

    function stop(e) {
        e.stopPropagation();
    }

    function wire(root, toggle, bar, itemId) {
        // Keep clicks away from jellyfin-web card handlers (which would open the item or start playback).
        ['click', 'mousedown', 'touchstart', 'pointerdown', 'contextmenu'].forEach(function (type) {
            root.addEventListener(type, stop);
            bar.addEventListener(type, stop);
        });

        toggle.addEventListener('click', function (e) {
            e.preventDefault();
            if (bar.hidden) {
                // Keyboard, or touch (screen readers): focus the current level, it lives at the end of <body>.
                open(root, e.detail === 0 || !hoverCapable);
            } else if (!hoverCapable || e.detail === 0) {
                close(root, false);
            }
        });

        if (hoverCapable) {
            root.addEventListener('mouseenter', function () {
                if (!root.__rrSuppressHover) {
                    open(root, false);
                }
            });
            root.addEventListener('mouseleave', function () {
                root.__rrSuppressHover = false;
                scheduleClose(root);
            });
            bar.addEventListener('mouseenter', function () { clearTimeout(root.__rrCloseTimer); });
            bar.addEventListener('mouseleave', function () { scheduleClose(root); });
        }

        bar.addEventListener('click', function (e) {
            var button = e.target.closest ? e.target.closest('.rr-level') : null;
            if (!button) {
                return;
            }

            e.preventDefault();
            select(itemId, Number(button.getAttribute('data-value')));
            // Moving the bar back may count as entering the widget: do not reopen until the pointer leaves.
            root.__rrSuppressHover = true;
            setTimeout(function () { root.__rrSuppressHover = false; }, 1500);
            close(root, e.detail === 0);
        });

        bar.addEventListener('keydown', function (e) {
            var radios = Array.prototype.slice.call(bar.querySelectorAll('.rr-level'));
            var index = radios.indexOf(document.activeElement);
            var next = -1;
            switch (e.key) {
                case 'ArrowRight':
                case 'ArrowDown':
                    next = (index + 1) % radios.length;
                    break;
                case 'ArrowLeft':
                case 'ArrowUp':
                    next = (index - 1 + radios.length) % radios.length;
                    break;
                case 'Home':
                    next = 0;
                    break;
                case 'End':
                    next = radios.length - 1;
                    break;
                case 'Escape':
                    e.preventDefault();
                    e.stopPropagation();
                    close(root, true);
                    return;
                case 'Tab':
                    close(root, true);
                    return;
                default:
                    return;
            }

            e.preventDefault();
            e.stopPropagation();
            radios.forEach(function (r, i) { r.tabIndex = i === next ? 0 : -1; });
            radios[next].focus();
        });

        toggle.addEventListener('keydown', function (e) {
            if (e.key === 'Escape') {
                close(root, false);
            } else if ((e.key === 'ArrowUp' || e.key === 'ArrowDown') && !bar.hidden) {
                e.preventDefault();
                (bar.querySelector('.rr-level[tabindex="0"]') || bar.querySelector('.rr-level')).focus();
            }
        });

        bar.addEventListener('focusout', function (e) {
            if (e.relatedTarget && !bar.contains(e.relatedTarget) && !root.contains(e.relatedTarget)) {
                close(root, false);
            }
        });
    }

    document.addEventListener('click', function () {
        if (state.openWidget) {
            close(state.openWidget, false);
        }
    });

    // Esc closes a popup opened by hovering too, wherever the focus is (WCAG 1.4.13, docs/REVIEW.md A11Y-2).
    document.addEventListener('keydown', function (e) {
        if (state.openWidget && (e.key === 'Escape' || e.key === 'Esc')) {
            close(state.openWidget, state.openWidget.__rrBar.contains(document.activeElement));
        }
    });

    window.addEventListener('scroll', function () {
        if (!state.openWidget) {
            return;
        }

        // A screen reader scrolls to the focused level: follow it instead of closing.
        if (state.openWidget.__rrBar.contains(document.activeElement)) {
            positionBar(state.openWidget);
        } else {
            close(state.openWidget, false);
        }
    }, true);

    window.addEventListener('resize', function () {
        if (state.openWidget) {
            positionBar(state.openWidget);
        }
    });

    /* ---------- saving ---------- */

    function select(itemId, value) {
        var previous = Object.prototype.hasOwnProperty.call(state.ratings, itemId) ? state.ratings[itemId] : null;
        var next = previous === value ? null : value;
        var seq = (state.seq[itemId] || 0) + 1;
        state.seq[itemId] = seq;

        // Optimistic update, rolled back if the server refuses.
        state.ratings[itemId] = next;
        refreshItem(itemId);

        var call = next === null
            ? request('DELETE', 'Ratings/' + itemId)
            : request('PUT', 'Ratings/' + itemId, { value: next });
        call.then(function () {
            announce(next === null ? t('removed') : t('saved', levelName(next)));
        }, function (err) {
            if (otherAccount(err)) {
                return;
            }

            log('could not save the rating:', err && err.message);
            if (state.seq[itemId] === seq) {
                state.ratings[itemId] = previous;
                refreshItem(itemId);
            }

            toast(t('saveError'));
        });
    }

    // Our own elements by reference, never by id: an item overview may contain an element with the same id (WEB-1).
    var liveEl = null;
    var toastEl = null;

    // Created empty at start-up: a live region filled at the moment it is created is often not read (A11Y-3).
    function liveRegion() {
        if (!liveEl || !document.body.contains(liveEl)) {
            liveEl = document.createElement('div');
            liveEl.className = 'rr-sr-only';
            liveEl.setAttribute('aria-live', 'polite');
            document.body.appendChild(liveEl);
        }

        return liveEl;
    }

    function announce(text) {
        liveRegion().textContent = text;
    }

    function toast(text, ok) {
        if (!toastEl || !document.body.contains(toastEl)) {
            toastEl = document.createElement('div');
            toastEl.className = 'rr-toast';
            toastEl.setAttribute('role', 'alert');
            document.body.appendChild(toastEl);
        }

        var el = toastEl;
        el.classList.toggle('rr-toast-ok', !!ok);
        // Visible first, then the text: screen readers announce the alert when its content changes (A11Y-3).
        el.classList.add('rr-toast-show');
        el.textContent = text;
        clearTimeout(el.__rrTimer);
        el.__rrTimer = setTimeout(function () { el.classList.remove('rr-toast-show'); }, 5000);
    }

    /* ---------- scanning ---------- */

    function currentAdapter() {
        for (var i = 0; i < ADAPTERS.length; i++) {
            if (ADAPTERS[i].detect()) {
                return ADAPTERS[i];
            }
        }

        return ADAPTERS[ADAPTERS.length - 1];
    }

    function queryFirst(root, selectors) {
        for (var i = 0; i < selectors.length; i++) {
            var found = root.querySelector(selectors[i]);
            if (found) {
                return found;
            }
        }

        return null;
    }

    function queryAll(root, selectors) {
        for (var i = 0; i < selectors.length; i++) {
            var found = root.querySelectorAll(selectors[i]);
            if (found.length) {
                return found;
            }
        }

        return [];
    }

    function idFromLocation() {
        var match = /[?&]id=([0-9a-fA-F-]{32,36})/.exec(location.hash || location.search || '');
        return match ? normId(match[1]) : null;
    }

    function isDetailRoute() {
        return /details/i.test(location.hash || location.pathname || '');
    }

    function attach(heart, itemId) {
        var next = heart.nextElementSibling;
        var hasWidget = next && next.classList && next.classList.contains('rr-rating') && next.getAttribute('data-rr-item') === itemId;
        if (heart.getAttribute('data-rr-item') === itemId && (hasWidget || heart.hasAttribute('data-rr-skip'))) {
            return;
        }

        if (heart.getAttribute('data-rr-pending') === itemId) {
            return;
        }

        heart.setAttribute('data-rr-pending', itemId);
        getItemType(itemId).then(function (type) {
            return isRateable(type) ? inScope(itemId).then(function (ok) { return ok ? type : null; }) : type;
        }).then(function (type) {
            heart.removeAttribute('data-rr-pending');
            heart.setAttribute('data-rr-item', itemId);
            var sibling = heart.nextElementSibling;
            if (sibling && sibling.classList && sibling.classList.contains('rr-rating')) {
                sibling.parentNode.removeChild(sibling);
            }

            if (type === 'Series' && seriesMode() === 'Season') {
                addCopyToSeasonsButton(heart, itemId);
            }

            if (!isRateable(type)) {
                // Episodes, seasons (until per-season mode), music...: keep the original heart.
                heart.setAttribute('data-rr-skip', '');
                heart.classList.remove('rr-hidden-heart');
                if (state.focusAfterAttach === itemId) {
                    state.focusAfterAttach = null;
                    heart.focus();
                }

                return;
            }

            heart.removeAttribute('data-rr-skip');
            var widget = createWidget(itemId, heart);
            heart.parentNode.insertBefore(widget, heart.nextSibling);
            heart.classList.add('rr-hidden-heart');
            if (state.focusAfterAttach === itemId) {
                state.focusAfterAttach = null;
                widget.querySelector('.rr-toggle').focus();
            }

            loadRatings([itemId]);
        }).catch(function (err) {
            heart.removeAttribute('data-rr-pending');
            log('could not read item type, keeping the heart:', err && err.message);
        });
    }

    function addCopyToSeasonsButton(heart, seriesId) {
        // Per-season mode: offer to copy an existing series rating onto the seasons not rated yet.
        if (state.copiedSeries && state.copiedSeries[seriesId]) {
            return;
        }

        request('GET', 'Ratings/' + seriesId).then(function (rating) {
            if (!rating || rating.value === null || rating.value === undefined || rating.source !== 'explicit') {
                return;
            }

            // On its own line inside the ribbon (which is already offset next to the poster).
            var anchor = heart.parentNode;
            if (!anchor || !anchor.parentNode || anchor.parentNode.querySelector('.rr-copy-seasons[data-rr-item="' + seriesId + '"]')) {
                return;
            }

            anchor.parentNode.classList.add('rr-ribbon-wrap');
            var wrapper = document.createElement('div');
            wrapper.className = 'rr-copy-wrap';

            var button = document.createElement('button');
            button.type = 'button';
            button.className = 'rr-copy-seasons';
            button.setAttribute('data-rr-item', seriesId);
            button.textContent = t('copySeasons', levelName(rating.value));
            button.addEventListener('click', function (e) {
                e.preventDefault();
                e.stopPropagation();
                button.disabled = true;
                request('POST', 'Ratings/' + seriesId + '/CopyToSeasons').then(function (result) {
                    toast(t('copySeasons.done', String(result.copied)), true);
                    state.copiedSeries = state.copiedSeries || {};
                    state.copiedSeries[seriesId] = true;
                    state.ratings = {};
                    // The button goes away while it has the focus: keep it on the series' rating control (A11Y-5).
                    state.focusAfterAttach = seriesId;
                    wrapper.parentNode.removeChild(wrapper);
                    resetAll();
                    heart.focus();
                }, function (err) {
                    button.disabled = false;
                    log('copy to seasons failed:', err && err.message);
                    if (!otherAccount(err)) {
                        toast(t('saveError'));
                    }
                });
            });
            wrapper.appendChild(button);
            anchor.parentNode.insertBefore(wrapper, anchor.nextSibling);
        }, function () { /* no rating: nothing to offer */ });
    }

    function scanDetail(adapter, root) {
        if (!isDetailRoute()) {
            return;
        }

        var heart = queryFirst(root, adapter.detailHeart);
        var key = location.hash;
        if (!heart) {
            // The page may still be rendering: only note it once per page, never throw.
            if (!state.missingNoted[key] && root.querySelector && root.querySelector('.mainDetailButtons, .detailPagePrimaryContainer')) {
                state.missingNoted[key] = true;
                setTimeout(function () {
                    if (!queryFirst(activePage(adapter), adapter.detailHeart) && location.hash === key) {
                        log('Favorites button not found on this page (' + adapter.name + ' layout): leaving it unchanged.');
                    }
                }, 3000);
            }

            return;
        }

        var itemId = normId(heart.getAttribute('data-id')) || idFromLocation();
        if (itemId) {
            attach(heart, itemId);
        }
    }

    // The heart of a card: jellyfin-web's own button on string-built cards; on React cards (12.4) a plain MUI button
    // that only its icon identifies.
    function findCardHeart(card) {
        var legacy = card.querySelector('button[is="emby-ratingbutton"]') || card.querySelector('button[data-isfavorite]');
        if (legacy) {
            return legacy;
        }

        var heartIcon = card.querySelector('.cardOverlayButton-br svg[data-testid="FavoriteIcon"]');
        if (heartIcon && heartIcon.closest) {
            return heartIcon.closest('button');
        }

        // Our own home cards keep a place for the rating button instead of a heart.
        return card.querySelector('.rr-heart-slot');
    }

    // In the hover overlay of a card the heart's place is taken by one button that opens the four levels.
    function attachCard(card, itemId) {
        var known = Object.prototype.hasOwnProperty.call(state.ratings, itemId);
        var outside = state.ratings[itemId] === false;
        var heart = findCardHeart(card);
        var existing = card.querySelector('.rr-card-rating');
        if (!known || outside || !heart) {
            card.removeAttribute('data-rr-rate');
            if (existing) {
                existing.parentNode.removeChild(existing);
            }

            if (heart && outside) {
                heart.classList.remove('rr-hidden-heart');
            }

            return;
        }

        card.setAttribute('data-rr-rate', '');
        heart.classList.add('rr-hidden-heart');
        if (existing && existing.getAttribute('data-rr-item') === itemId && existing.parentNode === heart.parentNode) {
            return;
        }

        if (existing) {
            existing.parentNode.removeChild(existing);
        }

        var widget = createWidget(itemId, heart);
        widget.classList.add('rr-card-rating');
        heart.parentNode.insertBefore(widget, heart.nextSibling);
    }

    function scanCards(adapter, root) {
        // The heart of rateable items is hidden (it would count as a rating): the hover overlay gets a rating button
        // instead, and rated items a badge. Other items (episodes, music...) keep their heart.
        var hearts = queryAll(root, adapter.cardHeart);
        for (var i = 0; i < hearts.length; i++) {
            var heart = hearts[i];
            if (heart.closest && heart.closest('.mainDetailButtons')) {
                continue;
            }

            var owner = heart.closest ? heart.closest('.card') : null;
            var heartType = heart.getAttribute('data-itemtype') || (owner && owner.getAttribute('data-type'));
            var ownerId = owner ? normId(owner.getAttribute('data-id')) : null;
            if (ownerId && state.ratings[ownerId] === false) {
                heart.classList.remove('rr-hidden-heart');
            } else if (isRateable(heartType)) {
                heart.classList.add('rr-hidden-heart');
            }
        }

        var cards = root.querySelectorAll ? root.querySelectorAll('.card[data-id]') : [];
        var ids = [];
        for (var j = 0; j < cards.length; j++) {
            var card = cards[j];
            if (!isRateable(card.getAttribute('data-type'))) {
                continue;
            }

            var itemId = normId(card.getAttribute('data-id'));
            if (!itemId) {
                continue;
            }

            if (card.getAttribute('data-rr-card') !== itemId) {
                card.setAttribute('data-rr-card', itemId);
            }

            ids.push(itemId);
            renderBadge(card);
            attachCard(card, itemId);
        }

        loadRatings(ids);
    }

    function activePage(adapter) {
        return queryFirst(document, adapter.pageRoot) || document.body;
    }

    /* ---------- "For you" page (#/ratingsrecs) ---------- */

    /*
     * jellyfin-web has no API to add routes. An unknown route such as #/ratingsrecs shows its own
     * "page not found" view (.fallbackPage) inside the normal header and menu, in both layouts:
     * the page is drawn inside that view, whose own content is hidden.
     */
    var FOR_YOU_ROUTE = /^#\/ratingsrecs(?:[/?]|$)/;

    function isForYouRoute() {
        return FOR_YOU_ROUTE.test(location.hash || '');
    }

    function forYouType() {
        var match = /[?&]type=(Movie|Series)/i.exec(location.hash || '');
        return match && match[1].toLowerCase() === 'series' ? 'Series' : 'Movie';
    }

    // Home row titles link to one section of the page: #/ratingsrecs?section=recommended | rate.
    var SECTION_LINK = { recommended: '#/ratingsrecs?section=recommended', rate: '#/ratingsrecs?section=rate' };

    function forYouSection() {
        var match = /[?&]section=(recommended|rate)\b/i.exec(location.hash || '');
        return match ? match[1].toLowerCase() : null;
    }

    function scrollToSection(host, name) {
        var target = name && host.querySelector('#rr-section-' + name);
        if (target && target.scrollIntoView) {
            // scroll-margin-top in ratings.css keeps the title below the fixed header.
            target.scrollIntoView({ block: 'start' });
        }
    }

    // Icon font glyphs are generated content: keep them out of accessible names (docs/REVIEW.md A11Y-5).
    function hiddenIcon(className) {
        var glyph = el('span', className);
        glyph.setAttribute('aria-hidden', 'true');
        return glyph;
    }

    function el(tag, className, text) {
        var node = document.createElement(tag);
        if (className) {
            node.className = className;
        }

        if (text !== undefined && text !== null) {
            node.textContent = text;
        }

        return node;
    }

    function explanationText(explanation) {
        if (!explanation) {
            return '';
        }

        var parts = [];
        if (explanation.SimilarSeason) {
            var similar = explanation.SimilarSeason;
            var sentence = t('similarSeason', [explanation.BestSeasonNumber, similar.SeasonNumber, similar.SeriesName, levelNameForValue(similar.Value)]);
            if (similar.SharedCategory && similar.SharedValue) {
                sentence += ' — ' + t('sharedFeature', [t('feature.' + similar.SharedCategory).toLowerCase(), similar.SharedValue]);
            }

            parts.push(sentence);
        } else if (explanation.BecauseOf && explanation.BecauseOf.Name) {
            parts.push(t(explanation.BecauseOf.Value >= 3 ? 'becauseLoved' : 'becauseLiked', explanation.BecauseOf.Name));
        }

        var shared = explanation.SimilarSeason || {};
        (explanation.Features || []).forEach(function (feature) {
            var duplicate = feature.Category === shared.SharedCategory && feature.Value === shared.SharedValue;
            if (parts.length < 2 && !duplicate) {
                parts.push(t('feature.' + feature.Category) + ': ' + feature.Value);
            }
        });
        if (explanation.StartSeasonNumber && explanation.StartSeasonNumber !== 1) {
            parts.push(t('startFrom', explanation.StartSeasonNumber));
        }

        return parts.join(' · ');
    }

    function itemCard(item, explanation, serverId) {
        var id = normId(item.Id);
        var card = el('div', 'rr-card');
        var link = el('a', 'rr-card-link');
        link.href = '#/details?id=' + id + (serverId ? '&serverId=' + serverId : '');
        var poster = el('div', 'rr-card-image');
        var tag = item.ImageTags && item.ImageTags.Primary;
        if (tag) {
            poster.style.backgroundImage = 'url("' + apiClient().getScaledImageUrl(item.Id, { type: 'Primary', maxWidth: 300, tag: tag }) + '")';
        } else {
            poster.appendChild(el('span', 'rr-card-placeholder', item.Name));
        }

        link.appendChild(poster);

        // A season alone ("Season 1") says nothing: show the series name, with the season underneath.
        var isSeason = item.Type === 'Season' && item.SeriesName;
        link.appendChild(el('div', 'rr-card-title', isSeason ? item.SeriesName : item.Name));
        if (isSeason) {
            link.appendChild(el('div', 'rr-card-meta', item.Name + (item.ProductionYear ? ' · ' + item.ProductionYear : '')));
        } else if (item.ProductionYear) {
            link.appendChild(el('div', 'rr-card-meta', String(item.ProductionYear)));
        }

        card.appendChild(link);
        var why = explanationText(explanation);
        if (why) {
            card.appendChild(el('div', 'rr-card-why', why));
        }

        // The plugin's plain card (fallback rows): a read-only badge when rated; the rating is given on the item's page.
        if (isRateable(item.Type)) {
            card.setAttribute('data-rr-card', id);
            renderBadge(card);
            loadRatings([id]);
        }

        return card;
    }

    /* ---------- rows: home ("Recommended for you", "Watched, to rate") and detail page ("Similar, picked for you") ---------- */

    // jellyfin-web's own elements (emby-scroller, emby-itemscontainer...) are created the way it creates them: parsed
    // from markup with the "is" attribute. Only fixed strings are parsed; item data is set afterwards as attributes.
    function createIs(tag, is, className) {
        var holder = document.createElement('div');
        holder.innerHTML = '<' + tag + ' is="' + is + '"></' + tag + '>';
        var node = holder.children[0];
        holder.removeChild(node);
        if (className) {
            node.className = className;
        }

        return node;
    }

    function overlayIcon(name) {
        var span = el('span', 'material-icons cardOverlayButtonIcon cardOverlayButtonIcon-hover ' + name);
        span.setAttribute('aria-hidden', 'true');
        return span;
    }

    /*
     * A card with jellyfin-web's own markup (12.4 cardBuilder, portrait shape), so that inside an emby-itemscontainer it
     * behaves like the cards of the other home rows: hover overlay with play, played and menu, same size, same clicks.
     * The heart is not drawn: its place is a slot that scanCards fills with the rating button.
     */
    function nativeCard(item, explanation, serverId, index) {
        var id = normId(item.Id);
        var isSeason = item.Type === 'Season' && item.SeriesName;
        var name = isSeason ? item.SeriesName : item.Name;
        var card = el('div', 'card overflowPortraitCard card-hoverable card-withuserdata rr-native-card');
        card.setAttribute('data-index', String(index));
        card.setAttribute('data-isfolder', String(!!item.IsFolder));
        card.setAttribute('data-serverid', item.ServerId || serverId || '');
        card.setAttribute('data-id', item.Id);
        card.setAttribute('data-type', item.Type || '');
        if (item.MediaType) {
            card.setAttribute('data-mediatype', item.MediaType);
        }

        var box = el('div', 'cardBox cardBox-bottompadded');
        var scalable = el('div', 'cardScalable');
        scalable.appendChild(el('div', 'cardPadder cardPadder-overflowPortrait'));
        var image = el('a', 'cardImageContainer coveredImage cardContent itemAction');
        image.href = '#/details?id=' + id + (serverId ? '&serverId=' + serverId : '');
        image.setAttribute('data-action', 'link');
        image.setAttribute('aria-label', name || '');
        var tag = item.ImageTags && item.ImageTags.Primary;
        if (tag) {
            image.style.backgroundImage = 'url("' + apiClient().getScaledImageUrl(item.Id, { type: 'Primary', maxWidth: 400, tag: tag }) + '")';
        } else {
            image.appendChild(el('div', 'cardText cardDefaultText', name));
        }

        scalable.appendChild(image);
        if (hoverCapable) {
            var buttonClass = 'cardOverlayButton cardOverlayButton-hover itemAction paper-icon-button-light';
            var overlay = el('div', 'cardOverlayContainer itemAction');
            overlay.setAttribute('data-action', 'link');
            var play = createIs('button', 'paper-icon-button-light', buttonClass + ' cardOverlayFab-primary');
            play.setAttribute('data-action', 'resume');
            play.title = t('play');
            play.appendChild(overlayIcon('play_arrow'));
            overlay.appendChild(play);
            var corner = el('div', 'cardOverlayButton-br flex');
            var played = createIs('button', 'emby-playstatebutton', buttonClass);
            played.type = 'button';
            played.setAttribute('data-action', 'none');
            played.setAttribute('data-id', item.Id);
            played.setAttribute('data-serverid', item.ServerId || serverId || '');
            played.setAttribute('data-itemtype', item.Type || '');
            played.setAttribute('data-played', String(!!(item.UserData && item.UserData.Played)));
            played.appendChild(overlayIcon('check'));
            corner.appendChild(played);
            var slot = el('span', 'rr-heart-slot ' + buttonClass);
            slot.hidden = true;
            corner.appendChild(slot);
            var more = createIs('button', 'paper-icon-button-light', buttonClass);
            more.setAttribute('data-action', 'menu');
            more.title = t('more');
            more.appendChild(overlayIcon('more_vert'));
            corner.appendChild(more);
            overlay.appendChild(corner);
            scalable.appendChild(overlay);
        }

        box.appendChild(scalable);
        var footer = el('div', 'cardFooter cardFooter-transparent');
        var title = el('div', 'cardText cardTextCentered cardText-first');
        title.appendChild(el('bdi', '', name));
        footer.appendChild(title);
        var second = isSeason ? item.Name + (item.ProductionYear ? ' · ' + item.ProductionYear : '') : (item.ProductionYear ? String(item.ProductionYear) : '');
        footer.appendChild(el('div', 'cardText cardText-secondary cardTextCentered', second || '\u00a0'));
        var why = explanationText(explanation);
        if (why) {
            footer.appendChild(el('div', 'cardText cardText-secondary cardTextCentered rr-card-why', why));
        }

        box.appendChild(footer);
        card.appendChild(box);
        return card;
    }

    // A home row built like jellyfin-web's own: its scroller (arrow buttons, same margins) around its item container.
    function nativeRowSection(className, title, link, response, withExplanations) {
        var section = rowSection(className, title, link, { Items: [] }, false);
        var old = section.querySelector('.rr-row-wrap');
        old.parentNode.removeChild(old);
        section.classList.add('rr-native-section');
        var scroller = createIs('div', 'emby-scroller', 'padded-top-focusscale padded-bottom-focusscale');
        scroller.setAttribute('data-centerfocus', 'true');
        var container = createIs('div', 'emby-itemscontainer', 'itemsContainer scrollSlider focuscontainer-x');
        var serverId = apiClient().serverId ? apiClient().serverId() : '';
        (response.Items || []).forEach(function (item, i) {
            container.appendChild(nativeCard(item, withExplanations ? (response.Explanations || [])[i] : null, serverId, i));
        });
        scroller.appendChild(container);
        section.appendChild(scroller);

        // If jellyfin-web's elements did not take over (they mark themselves), fall back to a plain scrolling row of links.
        setTimeout(function () {
            if (!scroller.classList.contains('emby-scroller')) {
                section.classList.add('rr-row-fallback');
                log('native scroller not available: plain row used for', className);
            }
        }, 1500);
        return section;
    }

    // The native row, or the plugin's simple row if building it fails: a home row never just disappears.
    function homeRow(className, title, link, response, withExplanations) {
        try {
            return nativeRowSection(className, title, link, response, withExplanations);
        } catch (err) {
            log('native home row failed, simple row used:', err && err.message);
            return rowSection(className, title, link, response, withExplanations);
        }
    }

    function rowSection(className, title, link, response, withExplanations) {
        var section = el('div', 'verticalSection rr-row-section ' + className);
        var header = el('div', 'sectionTitleContainer sectionTitleContainer-cards padded-left');
        var heading = el('h2', 'sectionTitle sectionTitle-cards', title);
        if (link) {
            var a = el('a', 'rr-section-link');
            a.href = link;
            a.appendChild(heading);
            a.appendChild(hiddenIcon('material-icons chevron_right'));
            header.appendChild(a);
        } else {
            header.appendChild(heading);
        }

        section.appendChild(header);
        // The padding sits on a wrapper: cards scroll inside the same left and right edges as jellyfin-web's own rows.
        var wrap = el('div', 'rr-row-wrap padded-left padded-right');
        var row = el('div', 'rr-row');
        var serverId = apiClient().serverId ? apiClient().serverId() : '';
        (response.Items || []).forEach(function (item, i) {
            row.appendChild(itemCard(item, withExplanations ? (response.Explanations || [])[i] : null, serverId));
        });
        wrap.appendChild(row);
        section.appendChild(wrap);
        return section;
    }

    function isHomeRoute() {
        var hash = location.hash || '';
        return hash === '' || hash === '#/' || /^#\/home(\.html)?(\?(?!.*tab=[1-9]).*)?$/.test(hash);
    }

    // jellyfin-web's default home sections by index; a user's own choice is in the display preferences.
    var HOME_DEFAULTS = ['smalllibrarytiles', 'resume', 'resumeaudio', 'resumebook', 'livetv', 'nextup', 'latestmedia', 'none', 'none', 'none'];
    var HOME_RANK = { resume: 0, nextup: 1, smalllibrarytiles: 2, librarybuttons: 2 };

    function loadHomeTypes() {
        if (state.homeTypes || state.homeTypesLoading) {
            return;
        }

        var client = apiClient();
        var asker = state.userId;
        var done = function (prefs) {
            var custom = (prefs && prefs.CustomPrefs) || {};
            state.homeTypesLoading = false;
            // Another account signed in meanwhile: its own home layout is read by the next scan.
            if (state.userId !== asker) {
                schedule();
                return;
            }

            state.homeTypes = HOME_DEFAULTS.map(function (fallback, i) {
                var type = custom['homesection' + i] || fallback;
                return type === 'folders' ? HOME_DEFAULTS[0] : type;
            });
            schedule();
        };
        state.homeTypesLoading = true;
        try {
            client.getDisplayPreferences('usersettings', client.getCurrentUserId(), 'emby').then(done, function () { done(null); });
        } catch (e) {
            done(null);
        }
    }

    // After the plugin's rows: Continue Watching, Next Up, My Media, then the rest as the user had them. The sections
    // are only moved (jellyfin-web finds them by class), and only when the order differs, so nothing loops.
    function orderHomeSections(container) {
        loadHomeTypes();
        if (!state.homeTypes) {
            return;
        }

        var sections = [];
        for (var i = 0; i < 11; i++) {
            var section = container.querySelector('.section' + i);
            if (section && section.parentNode === container) {
                var rank = HOME_RANK[state.homeTypes[i]];
                sections.push({ node: section, rank: rank === undefined ? 3 : rank, index: i });
            }
        }

        sections.sort(function (a, b) { return a.rank - b.rank || a.index - b.index; });
        var previous = container.querySelector('.rr-home-rows');
        if (previous && previous.parentNode !== container) {
            previous = null;
        }

        sections.forEach(function (s) {
            var expected = previous ? previous.nextElementSibling : container.firstElementChild;
            if (expected !== s.node) {
                container.insertBefore(s.node, expected);
            }

            previous = s.node;
        });
    }

    function renderHomeRows(root) {
        if (BOOT.homeRows === 'off' || !isHomeRoute() || !root || !root.querySelector) {
            return;
        }

        var container = root.querySelector('.homeSectionsContainer');
        if (!container) {
            return;
        }

        // Home Screen Sections renders its own sections (data-page attribute): ours are among them if the user added them.
        if (container.querySelector('.verticalSection[data-page]')) {
            decorateHomeScreenSections(container);
            return;
        }

        // Wait until jellyfin-web has drawn its standard home, then add ours on top (no Home Screen Sections home).
        if (!container.querySelector('.section0')) {
            return;
        }

        if (BOOT.homeOrder !== false) {
            orderHomeSections(container);
        }

        if (state.homeLoading) {
            return;
        }

        var existing = container.querySelector('.rr-home-rows');
        if (!state.homeStale && ((existing && existing.getAttribute('data-rr-user') === state.userId) || waiting('home:' + state.userId))) {
            return;
        }

        var homeKey = 'home:' + state.userId;

        state.homeStale = false;
        state.homeLoading = true;
        Promise.all([
            request('GET', 'Recommendations?limit=' + (BOOT.homeRowSize || 20)),
            request('GET', 'RateThese?limit=' + (BOOT.homeRowSize || 20)).catch(function () { return { Items: [] }; })
        ]).then(function (results) {
            state.homeLoading = false;
            var block = el('div', 'rr-home-rows');
            block.setAttribute('data-rr-user', state.userId);
            if (results[0].Items && results[0].Items.length) {
                block.appendChild(homeRow('rr-home-recommended', t('forYou.recommended'), SECTION_LINK.recommended, results[0], true));
            }

            // Watched but not rated yet: no row when there is nothing to rate.
            if (results[1].Items && results[1].Items.length) {
                block.appendChild(homeRow('rr-home-ratethese', t('rateThese'), SECTION_LINK.rate, results[1], false));
            }

            var old = container.querySelector('.rr-home-rows');
            if (old) {
                old.parentNode.removeChild(old);
            }

            if (block.children.length) {
                container.insertBefore(block, container.firstChild);
            }

            if (results[0].Status === 'Computing') {
                settle(homeKey, false);
            } else if (!block.children.length) {
                settle(homeKey, true);
            }
        }, function (err) {
            state.homeLoading = false;
            settle(homeKey, false);
            log('could not load the home rows:', err && err.message);
        });
    }

    function decorateHomeScreenSections(container) {
        // Our registered titles (server language) are relabelled in the user's language, linked to the "For you"
        // page, and the recommended cards get their explanation line.
        var titles = container.querySelectorAll('.verticalSection[data-page] .sectionTitle');
        for (var i = 0; i < titles.length; i++) {
            var title = titles[i];
            var text = (title.textContent || '').trim();
            var kind = /^(Recommended for you|Consigliati per te)$/.test(text) ? 'recommended' : (/^(Watched, to rate|Già visti, da valutare|Rate these|Valuta questi)$/.test(text) ? 'ratethese' : null);
            if (!kind || title.getAttribute('data-rr-done')) {
                continue;
            }

            title.setAttribute('data-rr-done', '1');
            title.textContent = kind === 'recommended' ? t('forYou.recommended') : t('rateThese');
            var section = title.closest('.verticalSection');
            section.classList.add(kind === 'recommended' ? 'rr-home-recommended' : 'rr-home-ratethese');
            if (!title.closest('a')) {
                var link = el('a', 'rr-section-link');
                link.href = kind === 'recommended' ? SECTION_LINK.recommended : SECTION_LINK.rate;
                title.parentNode.insertBefore(link, title);
                link.appendChild(title);
            }

            if (kind === 'recommended') {
                addExplanationsToCards(section);
            }
        }
    }

    function addExplanationsToCards(section) {
        request('GET', 'Recommendations?limit=' + (BOOT.homeRowSize || 20)).then(function (response) {
            var byId = {};
            (response.Items || []).forEach(function (item, i) { byId[normId(item.Id)] = (response.Explanations || [])[i]; });
            var cards = section.querySelectorAll('.card[data-id]');
            for (var i = 0; i < cards.length; i++) {
                var why = explanationText(byId[normId(cards[i].getAttribute('data-id'))]);
                var footer = cards[i].querySelector('.cardFooter') || cards[i].querySelector('.cardBox');
                if (why && footer && !footer.querySelector('.rr-card-why')) {
                    footer.appendChild(el('div', 'rr-card-why', why));
                }
            }
        }, function () { /* explanations are optional */ });
    }

    function renderSimilarRow(root) {
        if (!BOOT.similarRow || !isDetailRoute() || !root || !root.querySelector) {
            return;
        }

        var itemId = idFromLocation();
        if (!itemId || root.querySelector('.rr-similar-section[data-rr-item="' + itemId + '"]') || state.similarPending === itemId || waiting('similar:' + itemId)) {
            return;
        }

        // 10.11: .detailPageContent; 12 (both layouts): .detailPageSecondaryContainer.
        var content = root.querySelector('.detailPageContent, .detailPageSecondaryContainer, .detailPageWrapperContainer');
        if (!content) {
            return;
        }

        state.similarPending = itemId;
        getItemType(itemId).then(function (type) {
            if (type !== 'Movie' && type !== 'Series') {
                return null;
            }

            // Outside the libraries the plugin works in there is no row: asking would only be refused, again and again.
            return inScope(itemId).then(function (ok) {
                return ok ? request('GET', 'Similar/' + itemId + '?limit=' + (BOOT.similarRowSize || 12)) : null;
            });
        }).then(function (response) {
            state.similarPending = null;
            var stale = root.querySelectorAll('.rr-similar-section');
            for (var i = 0; i < stale.length; i++) {
                stale[i].parentNode.removeChild(stale[i]);
            }

            if (!response || !response.Items || !response.Items.length || idFromLocation() !== itemId) {
                settle('similar:' + itemId, !response || response.Status !== 'Computing');
                return;
            }

            var section = homeRow('rr-similar-section', t('similar.title'), null, response, true);
            section.setAttribute('data-rr-item', itemId);

            // Right below jellyfin-web's own "More like this", or at the end of the details.
            var native = root.querySelector('#similarCollapsible') || (root.querySelector('.similarContent') && root.querySelector('.similarContent').closest('.verticalSection'));
            if (native && native.parentNode) {
                native.parentNode.insertBefore(section, native.nextSibling);
            } else {
                content.appendChild(section);
            }
        }).catch(function (err) {
            state.similarPending = null;
            settle('similar:' + itemId, false);
            log('could not load similar items:', err && err.message);
        });
    }

    /* ---------- side menu entry and Plugin Pages ---------- */

    function addMenuEntry() {
        if (BOOT.menuEntry === false) {
            return;
        }

        // Legacy drawer.
        var home = document.querySelector('.mainDrawer a.navMenuOption[href="#/home"]');
        if (home && !home.parentNode.querySelector('.rr-menu-foryou')) {
            var a = el('a', 'navMenuOption lnkMediaFolder emby-button rr-menu-foryou');
            a.href = '#/ratingsrecs';
            a.appendChild(hiddenIcon('material-icons navMenuOptionIcon thumb_up'));
            a.appendChild(el('span', 'navMenuOptionText', t('forYou.title')));
            home.parentNode.insertBefore(a, home.nextSibling);
        }

        // Modern drawer (React/MUI): a copy of the "Home" entry, plain link without React handlers.
        var modernHome = document.querySelector('.MuiDrawer-root a[href="#/home"]');
        if (modernHome && !modernHome.parentNode.querySelector('.rr-menu-foryou')) {
            var clone = modernHome.cloneNode(true);
            clone.classList.add('rr-menu-foryou');
            clone.classList.remove('Mui-selected');
            clone.removeAttribute('aria-current');
            clone.setAttribute('href', '#/ratingsrecs');
            var label = clone.querySelector('.MuiListItemText-primary') || clone.querySelector('.MuiTypography-root');
            if (label) {
                label.textContent = t('forYou.title');
            }

            var icon = clone.querySelector('.MuiListItemIcon-root');
            if (icon) {
                icon.innerHTML = svg(THUMB_UP, false);
            }

            modernHome.parentNode.insertBefore(clone, modernHome.nextSibling);
        }

        hideDuplicateDrawerEntries();
        addModernTopBarEntry();
        addModernUserMenuEntry();
    }

    function setButtonContent(button, text, path) {
        // Keeps the MUI start-icon span, replaces its SVG with our icon (the thumb unless another is given) and the label text.
        var icon = button.querySelector('.MuiButton-startIcon, .MuiListItemIcon-root');
        if (icon) {
            icon.innerHTML = svg(path || THUMB_UP, false);
        }

        var label = button.querySelector('.MuiListItemText-primary, .MuiTypography-root');
        if (label) {
            label.textContent = text;
            return;
        }

        for (var i = button.childNodes.length - 1; i >= 0; i--) {
            if (button.childNodes[i].nodeType === 3) {
                button.removeChild(button.childNodes[i]);
            }
        }

        button.appendChild(document.createTextNode(text));
    }

    function addModernTopBarEntry() {
        // Modern layout on wide screens has no side menu: the libraries are buttons in the top bar.
        var bar = document.querySelector('.MuiAppBar-root .MuiToolbar-root .MuiStack-root');
        if (!bar || bar.querySelector('.rr-appbar-foryou')) {
            return;
        }

        var model = bar.querySelector('a.MuiButton-root[href="#/home?tab=1"]') || bar.querySelector('a.MuiButton-root[href^="#/"]:not([href="#/"])');
        if (!model) {
            return;
        }

        var button = model.cloneNode(true);
        button.classList.add('rr-appbar-foryou');
        button.setAttribute('href', '#/ratingsrecs');
        button.removeAttribute('aria-current');
        setButtonContent(button, t('forYou.title'));
        bar.insertBefore(button, model);
    }

    function hideDuplicateDrawerEntries() {
        // Our own drawer entry is already there: hide the Plugin Pages copy ("For you" in the server language).
        var drawers = document.querySelectorAll('.mainDrawer, .MuiDrawer-root');
        for (var i = 0; i < drawers.length; i++) {
            if (!drawers[i].querySelector('.rr-menu-foryou')) {
                continue;
            }

            var copies = drawers[i].querySelectorAll('a[href*="RatingsRecs/Web/foryou"]');
            for (var j = 0; j < copies.length; j++) {
                copies[j].classList.add('rr-hidden-duplicate');
            }
        }
    }

    function addModernUserMenuEntry() {
        var menu = document.getElementById('app-user-menu');
        if (!menu) {
            return;
        }

        // Plugin Pages adds "For you" in the server language: show it in the user's language.
        var pluginPagesItem = menu.querySelector('a[href*="RatingsRecs/Web/foryou"]');
        if (pluginPagesItem) {
            if (!pluginPagesItem.getAttribute('data-rr-label')) {
                pluginPagesItem.setAttribute('data-rr-label', '1');
                setButtonContent(pluginPagesItem, t('forYou.title'));
            }

            return;
        }

        var settings = menu.querySelector('a[href="#/mypreferencesmenu"]');
        if (!settings || menu.querySelector('.rr-usermenu-foryou')) {
            return;
        }

        var item = settings.cloneNode(true);
        item.classList.add('rr-usermenu-foryou');
        item.setAttribute('href', '#/ratingsrecs');
        setButtonContent(item, t('forYou.title'));
        settings.parentNode.insertBefore(item, settings.nextSibling);
    }

    function handlePluginPagesRoute() {
        // Plugin Pages opens #/userpluginsettings.html?pageUrl=/RatingsRecs/Web/foryou.html: show our page instead.
        var hash = location.hash || '';
        if (/^#\/userpluginsettings/i.test(hash) && /RatingsRecs(%2F|\/)Web(%2F|\/)foryou/i.test(hash)) {
            location.replace('#/ratingsrecs');
        }
    }

    function renderSection(container, title, response, withExplanations, name) {
        var section = el('section', 'rr-section');
        if (name) {
            section.id = 'rr-section-' + name;
        }

        if (title) {
            section.appendChild(el('h2', 'rr-section-title', title));
        }

        var serverId = apiClient().serverId ? apiClient().serverId() : '';
        var grid;
        try {
            // jellyfin-web's own cards in its item container: hover controls and clicks as everywhere else.
            grid = createIs('div', 'emby-itemscontainer', 'itemsContainer rr-grid rr-native-grid');
            (response.Items || []).forEach(function (item, i) {
                grid.appendChild(nativeCard(item, withExplanations ? (response.Explanations || [])[i] : null, serverId, i));
            });
            var native = grid;
            setTimeout(function () {
                // Not taken over by jellyfin-web (its container has this method): plain links without the overlay.
                if (typeof native.refreshItems !== 'function') {
                    native.classList.add('rr-row-fallback');
                }
            }, 1500);
        } catch (err) {
            log('native grid failed, simple cards used:', err && err.message);
            grid = el('div', 'rr-grid');
            (response.Items || []).forEach(function (item, i) {
                grid.appendChild(itemCard(item, withExplanations ? (response.Explanations || [])[i] : null, serverId));
            });
        }

        section.appendChild(grid);
        container.appendChild(section);
    }

    function preferencesBlock() {
        var block = el('div', 'rr-prefs');
        var prefs = state.prefs;
        if (!prefs || !prefs.canChooseSeriesMode) {
            return block;
        }

        var label = el('label', 'rr-prefs-label', t('prefs.seriesMode'));
        var select = el('select', 'rr-prefs-select');
        select.id = 'rr-series-mode';
        label.htmlFor = select.id;
        var options = [['', t('mode.default', t('mode.' + prefs.defaultSeriesMode))], ['Series', t('mode.Series')], ['Season', t('mode.Season')], ['Both', t('mode.Both')]];
        options.forEach(function (o) {
            var option = el('option', null, o[1]);
            option.value = o[0];
            option.selected = (prefs.userSeriesMode || '') === o[0];
            select.appendChild(option);
        });
        select.addEventListener('change', function () {
            request('PUT', 'Preferences', { seriesMode: select.value || null }).then(function (updated) {
                state.prefs = updated;
                state.prefsLoadedAt = Date.now();
                toast(t('prefs.saved'), true);
                resetAll();
            }, function (err) {
                log('could not save preferences:', err && err.message);
                if (!otherAccount(err)) {
                    toast(t('saveError'));
                }
            });
        });
        block.appendChild(label);
        block.appendChild(select);
        // The explanation is a tooltip and the accessible description, not a line of its own.
        var hint = el('p', 'rr-prefs-hint rr-sr-only', t('prefs.hint'));
        hint.id = 'rr-series-mode-hint';
        select.title = t('prefs.hint');
        select.setAttribute('aria-describedby', hint.id);
        block.appendChild(hint);
        return block;
    }

    function renderForYou(root) {
        if (!isForYouRoute()) {
            // Left "For you": give the page jellyfin-web reuses back as it was (docs/REVIEW.md WEB-3).
            var stale = document.querySelector('.rr-foryou-host');
            if (stale) {
                stale.classList.remove('rr-foryou-host');
                stale.removeAttribute('data-rr-foryou');
                var block = stale.querySelector('.rr-foryou');
                if (block) {
                    block.parentNode.removeChild(block);
                }
            }

            return;
        }

        // The "not found" view is <div id="fallbackPage" class="page ..."> in 10.11 and 12 (both layouts). Pages kept
        // hidden by jellyfin-web (inside .hide) are skipped: one of them may carry a look-alike element (WEB-1).
        var host = null;
        var candidates = document.querySelectorAll('#fallbackPage, .fallbackPage');
        for (var c = 0; c < candidates.length && !host; c++) {
            if (!candidates[c].closest('.hide')) {
                host = candidates[c];
            }
        }
        if (!host && root && root.classList && root.classList.contains('page')) {
            host = root;
        }

        if (!host) {
            return;
        }

        // Legacy header title of the "not found" view (jellyfin-web may write it again on viewshow).
        var headerTitle = document.querySelector('.skinHeader .pageTitle');
        if (headerTitle && headerTitle.textContent !== t('forYou.title')) {
            headerTitle.textContent = t('forYou.title');
        }

        var key = location.hash + '|' + state.userId;
        if (host.getAttribute('data-rr-foryou') === key) {
            return;
        }

        host.setAttribute('data-rr-foryou', key);
        host.classList.add('rr-foryou-host');
        var old = host.querySelector('.rr-foryou');
        // A tab click changes the hash and rebuilds the page: the focus goes back to the new active tab (A11Y-5).
        var hadFocus = !!old && (old.contains(document.activeElement) || document.activeElement === document.body);
        if (old) {
            old.parentNode.removeChild(old);
        }

        var type = forYouType();
        var page = el('div', 'rr-foryou padded-left padded-right');
        // Title with the quiz as a small quiet action beside it; then one bar: tabs left, the series preference right.
        var top = el('div', 'rr-foryou-top');
        top.appendChild(el('h1', 'rr-foryou-title', t('forYou.title')));
        if (BOOT.quiz) {
            var retake = quizButton('rr-quiz-retake', '', retakeQuiz);
            retake.innerHTML = svg(QUIZ_ICON, false) + '<span></span>';
            retake.querySelector('span').textContent = t('quiz.retake');
            top.appendChild(retake);
        }

        page.appendChild(top);
        var bar = el('div', 'rr-foryou-bar');
        // Links that navigate, not ARIA tabs (there are no tab panels): the current one is marked aria-current (A11Y-5).
        var tabs = el('nav', 'rr-tabs');
        tabs.setAttribute('aria-label', t('forYou.title'));
        [['Movie', 'tab.movies'], ['Series', 'tab.series']].forEach(function (tab) {
            var a = el('a', 'rr-tab' + (tab[0] === type ? ' rr-tab-active' : ''), t(tab[1]));
            a.href = '#/ratingsrecs?type=' + tab[0];
            if (tab[0] === type) {
                a.setAttribute('aria-current', 'page');
            }

            tabs.appendChild(a);
        });
        bar.appendChild(tabs);
        bar.appendChild(preferencesBlock());
        page.appendChild(bar);
        var body = el('div', 'rr-foryou-body');
        body.appendChild(el('p', 'rr-foryou-status', '…'));
        body.setAttribute('aria-busy', 'true');
        page.appendChild(body);
        host.appendChild(page);
        document.title = t('forYou.title');
        if (hadFocus) {
            tabs.querySelector('.rr-tab-active').focus();
        }

        Promise.all([
            request('GET', 'Recommendations?limit=100&type=' + type),
            request('GET', 'RateThese?limit=40&type=' + type).catch(function () { return { Items: [] }; })
        ]).then(function (results) {
            if (host.getAttribute('data-rr-foryou') !== key) {
                return;
            }

            var recs = results[0];
            var toRate = results[1];
            body.innerHTML = '';
            body.removeAttribute('aria-busy');
            if (recs.Status === 'Computing') {
                body.appendChild(el('p', 'rr-foryou-status', t('forYou.computing')));
                setTimeout(function () {
                    if (host.getAttribute('data-rr-foryou') === key) {
                        host.removeAttribute('data-rr-foryou');
                        schedule();
                    }
                }, 5000);
                return;
            }

            if (recs.IsColdStart) {
                body.appendChild(el('p', 'rr-foryou-note', t('forYou.coldStart', String(recs.ExplicitRatingCount || 0))));
            }

            if (toRate.Items && toRate.Items.length) {
                renderSection(body, t('rateThese'), toRate, false, 'rate');
            } else if (forYouSection() === 'rate') {
                // Reached through "Watched, to rate" with nothing left to rate: say how to get there. Otherwise the
                // empty section is left out.
                var empty = el('section', 'rr-section');
                empty.id = 'rr-section-rate';
                empty.appendChild(el('h2', 'rr-section-title', t('rateThese')));
                empty.appendChild(el('p', 'rr-foryou-status', t('forYou.rateEmpty')));
                body.appendChild(empty);
            }

            if (recs.Items && recs.Items.length) {
                renderSection(body, t('forYou.recommended'), recs, true, 'recommended');
            } else {
                body.appendChild(el('p', 'rr-foryou-status', t('forYou.empty')));
            }

            scrollToSection(host, forYouSection());
        }, function (err) {
            body.innerHTML = '';
            body.removeAttribute('aria-busy');
            body.appendChild(el('p', 'rr-foryou-status', t('loadError')));
            log('could not load recommendations:', err && err.message);
        });
    }

    /* ---------- taste quiz ---------- */

    /*
     * A full-screen dialog over the home screen: one title at a time, four levels or "Haven't seen it". Every answer is
     * saved at once by the server, which also decides the titles and when the run ends, so a reload resumes where it
     * was. Any failure closes the dialog and is logged: the quiz never leaves the page unusable.
     */
    var QUIZ_WAIT_MS = 20000;
    var quiz = { checked: false, open: false, loading: false, node: null, cards: [], info: null, busy: false, finishing: false, lastFocus: null, pushed: false };

    function maybeOpenQuiz() {
        if (!BOOT.quiz || quiz.checked || quiz.open || !isHomeRoute()) {
            return;
        }

        // Once per page load: the server says whether it is due.
        quiz.checked = true;
        request('GET', 'Quiz/State').then(function (info) {
            if (info && info.prompt && isHomeRoute()) {
                loadQuiz('GET', 'Quiz/Next?count=6');
            }
        }, function (err) {
            log('quiz state not available:', err && err.message);
        });
    }

    function retakeQuiz() {
        if (!quiz.open) {
            loadQuiz('POST', 'Quiz/Restart', true);
        }
    }

    function loadQuiz(method, path, asked) {
        // One at a time: a second click on "Take the taste quiz" would start another run on the server, and the titles
        // already on screen would no longer be the ones it expects.
        if (quiz.loading || quiz.open) {
            return;
        }

        quiz.loading = true;
        request(method, path).then(function (info) {
            var hasCards = !!(info && info.cards && info.cards.length);
            quiz.loading = false;
            // The quiz that opens by itself belongs to the home screen: not over a page the user has moved on to.
            if (quiz.open || (!asked && !isHomeRoute())) {
                return;
            }

            // Nothing to ask (quiz off, empty library, everything rated): stay out of the way, but say so when the
            // user asked for the quiz.
            if (!info || !info.enabled || (!hasCards && !info.shown)) {
                log('quiz not opened:', !info || !info.enabled ? 'switched off or no library chosen' : 'no title to ask');
                if (asked) {
                    toast(t('quiz.endEmpty'));
                }

                return;
            }

            openQuiz(info);
        }, function (err) {
            quiz.loading = false;
            quizFailed(err);
            if (asked && !otherAccount(err)) {
                toast(t('loadError'));
            }
        });
    }

    function quizFailed(err) {
        log('quiz closed after an error:', err && err.message);
        closeQuiz();
        refreshAfterQuiz();
    }

    // Titles may have been rated in the dialog: badges, rating buttons and home rows are read again.
    function refreshAfterQuiz() {
        state.ratings = {};
        state.homeStale = true;
        schedule();
    }

    function quizButton(className, label, onClick) {
        var button = el('button', className, label);
        button.type = 'button';
        button.addEventListener('click', function (e) {
            e.preventDefault();
            try {
                onClick();
            } catch (err) {
                quizFailed(err);
            }
        });
        return button;
    }

    function openQuiz(info) {
        quiz.info = info;
        quiz.cards = (info.cards || []).slice();
        quiz.busy = false;
        quiz.finishing = false;
        quiz.lastFocus = document.activeElement;
        var overlay = el('div', 'rr-quiz');
        overlay.setAttribute('role', 'dialog');
        overlay.setAttribute('aria-modal', 'true');
        overlay.setAttribute('aria-labelledby', 'rr-quiz-title');
        var panel = el('div', 'rr-quiz-panel');
        var head = el('div', 'rr-quiz-head');
        var title = el('h2', 'rr-quiz-title', t('quiz.title'));
        title.id = 'rr-quiz-title';
        head.appendChild(title);
        var progress = el('span', 'rr-quiz-progress');
        progress.setAttribute('aria-live', 'polite');
        head.appendChild(progress);
        panel.appendChild(head);
        panel.appendChild(el('p', 'rr-quiz-intro', t('quiz.intro')));
        panel.appendChild(el('div', 'rr-quiz-body'));
        var foot = el('div', 'rr-quiz-foot');
        foot.appendChild(quizButton('rr-quiz-undo', t('quiz.undo'), quizUndo));
        foot.appendChild(quizButton('rr-quiz-later', t('quiz.later'), quizLater));
        foot.appendChild(quizButton('rr-quiz-finish', t('quiz.done'), quizDone));
        panel.appendChild(foot);
        if (hoverCapable) {
            panel.appendChild(el('p', 'rr-quiz-keys', t('quiz.keys')));
        }

        overlay.appendChild(panel);
        document.body.appendChild(overlay);
        quiz.node = overlay;
        quiz.open = true;
        document.addEventListener('keydown', quizKey, true);

        // The back button of the Android app closes the quiz like "Maybe later"; desktop history is left alone.
        if (!hoverCapable) {
            try {
                history.pushState({ rrQuiz: true }, '');
                quiz.pushed = true;
                window.addEventListener('popstate', quizBack);
            } catch (e) {
                quiz.pushed = false;
            }
        }

        renderQuiz();
    }

    function closeQuiz() {
        if (!quiz.open) {
            return;
        }

        quiz.open = false;
        document.removeEventListener('keydown', quizKey, true);
        if (window.removeEventListener) {
            window.removeEventListener('popstate', quizBack);
        }

        if (quiz.node && quiz.node.parentNode) {
            quiz.node.parentNode.removeChild(quiz.node);
        }

        quiz.node = null;
        if (quiz.pushed) {
            quiz.pushed = false;
            try {
                history.back();
            } catch (e) {
                // Nothing to undo.
            }
        }

        if (quiz.lastFocus && quiz.lastFocus.focus && document.body.contains(quiz.lastFocus)) {
            quiz.lastFocus.focus();
        }
    }

    function quizBack() {
        if (quiz.open) {
            // The history entry is already gone.
            quiz.pushed = false;
            quizLater();
        }
    }

    function renderQuiz() {
        var node = quiz.node;
        if (!node) {
            return;
        }

        var info = quiz.info;
        var body = node.querySelector('.rr-quiz-body');
        var ended = info.ended || !quiz.cards.length;
        body.innerHTML = '';
        node.querySelector('.rr-quiz-progress').textContent = t('quiz.progress', [info.rated, info.target]);
        node.querySelector('.rr-quiz-undo').disabled = !info.canUndo;
        // Enough ratings: "Done" takes the place of "Maybe later" (the end screen has its own).
        var enough = info.rated >= info.target;
        node.querySelector('.rr-quiz-later').hidden = ended || enough;
        node.querySelector('.rr-quiz-finish').hidden = ended || !enough;
        node.querySelector('.rr-quiz-intro').hidden = ended || info.shown > 0;
        var focus;
        if (ended) {
            body.appendChild(el('h3', 'rr-quiz-name', t('quiz.endTitle')));
            body.appendChild(el('p', 'rr-quiz-end', info.rated ? t('quiz.endText', info.rated) : t('quiz.endEmpty')));
            var actions = el('div', 'rr-quiz-actions');
            focus = quizButton('rr-quiz-done', t('quiz.done'), quizDone);
            actions.appendChild(focus);
            if (info.ended && info.canExtend) {
                actions.appendChild(quizButton('rr-quiz-more', t('quiz.more'), quizMore));
            }

            body.appendChild(actions);
        } else {
            var card = quiz.cards[0];
            var view = el('div', 'rr-quiz-card');
            var poster = el('img', 'rr-quiz-poster');
            poster.alt = '';
            poster.src = apiClient().getScaledImageUrl(card.itemId, { type: 'Primary', maxWidth: 400 });
            view.appendChild(poster);
            var text = el('div', 'rr-quiz-text');
            text.appendChild(el('h3', 'rr-quiz-name', card.name));
            var meta = [card.year, t(card.type === 'Series' ? 'quiz.series' : 'quiz.movie')].concat(card.genres || []).filter(function (x) { return x; });
            text.appendChild(el('p', 'rr-quiz-meta', meta.join(' · ')));
            text.appendChild(el('p', 'rr-quiz-overview', card.overview || ''));
            view.appendChild(text);
            body.appendChild(view);
            var answers = el('div', 'rr-quiz-answers');
            LEVELS.forEach(function (level) {
                var button = quizButton('rr-quiz-answer rr-quiz-' + level.cls, '', function () { quizAnswer(String(level.value)); });
                button.innerHTML = icon(level.icon) + '<span class="rr-quiz-label"></span>';
                button.querySelector('.rr-quiz-label').textContent = levelName(level.value);
                answers.appendChild(button);
                focus = focus || button;
            });
            answers.appendChild(quizButton('rr-quiz-answer rr-quiz-unseen', t('quiz.unseen'), function () { quizAnswer('unseen'); }));
            body.appendChild(answers);
        }

        if (focus && focus.focus) {
            focus.focus();
        }
    }

    // A call made for the dialog on screen. If that dialog is gone when the answer arrives (closed, or closed and
    // opened again), the answer is dropped: nothing more is asked of the server and nothing is drawn into another dialog.
    function quizCall(method, path, body) {
        var dialog = quiz.node;
        var gone = function () {
            return !quiz.open || quiz.node !== dialog;
        };
        var dropped = new Promise(function () { /* never settles */ });
        quiz.busy = true;
        return request(method, path, body).then(function (info) {
            if (gone()) {
                return dropped;
            }

            quiz.busy = false;
            return info;
        }, function (err) {
            if (gone()) {
                log('quiz answer ignored, the dialog is closed:', err && err.message);
                return dropped;
            }

            throw err;
        });
    }

    function quizAnswer(answer) {
        var card = quiz.cards[0];
        if (!quiz.open || quiz.busy || !card || quiz.info.ended) {
            return;
        }

        quizCall('POST', 'Quiz/Answer', { itemId: card.itemId, answer: answer }).then(function (info) {
            quiz.cards.shift();
            quiz.info = info;
            if (answer !== 'unseen') {
                state.ratings[normId(card.itemId)] = Number(answer);
            }

            if (info.ended || quiz.cards.length) {
                renderQuiz();
                return null;
            }

            return quizCall('GET', 'Quiz/Next?count=6').then(quizShow);
        }).then(null, quizFailed);
    }

    function quizShow(info) {
        quiz.info = info;
        quiz.cards = (info.cards || []).slice();
        renderQuiz();
    }

    function quizUndo() {
        if (!quiz.open || quiz.busy || !quiz.info.canUndo) {
            return;
        }

        quizCall('POST', 'Quiz/Undo').then(function (info) {
            // Its badge and button are read again from the server.
            state.ratings = {};
            quizShow(info);
        }).then(null, quizFailed);
    }

    function quizMore() {
        if (!quiz.open || quiz.busy) {
            return;
        }

        quizCall('POST', 'Quiz/Finish', { outcome: 'extend' }).then(function () {
            return quizCall('GET', 'Quiz/Next?count=6');
        }).then(quizShow).then(null, quizFailed);
    }

    function quizLater() {
        if (!quiz.open) {
            return;
        }

        // Closing while "Done" is being saved (Esc, the back button) must not postpone a quiz that is finished.
        if (!quiz.finishing) {
            request('POST', 'Quiz/Finish', { outcome: 'later' }).then(null, function (err) { log('quiz not postponed:', err && err.message); });
        }

        closeQuiz();
        refreshAfterQuiz();
    }

    function quizDone() {
        if (!quiz.open) {
            return;
        }

        if (quiz.busy) {
            return;
        }

        // The server recomputes the recommendations at once: a progress bar is shown meanwhile and the dialog closes
        // by itself when they are ready (or after a while, if the server is busy).
        quiz.busy = true;
        quiz.finishing = true;
        showQuizProgress();
        var started = Date.now();
        // This dialog only: closed by hand meanwhile, a quiz opened later is not this one.
        var dialog = quiz.node;
        var shown = function () {
            return quiz.open && quiz.node === dialog;
        };
        var finish = function () {
            if (!shown()) {
                return;
            }

            var bar = dialog.querySelector('.rr-quiz-bar-fill');
            if (bar) {
                bar.style.width = '100%';
            }

            setTimeout(function () {
                if (!shown()) {
                    return;
                }

                closeQuiz();
                refreshAfterQuiz();
            }, 500);
        };
        var poll = function () {
            if (!shown()) {
                return;
            }

            request('GET', 'Quiz/State').then(function (info) {
                if ((info && info.ready) || Date.now() - started > QUIZ_WAIT_MS) {
                    finish();
                } else {
                    setTimeout(poll, 1000);
                }
            }, finish);
        };
        request('POST', 'Quiz/Finish', { outcome: 'done' }).then(function (info) {
            if (info && info.ready) {
                finish();
            } else {
                setTimeout(poll, 800);
            }
        }, function (err) {
            log('quiz not finished:', err && err.message);
            finish();
        });
    }

    function showQuizProgress() {
        var node = quiz.node;
        var body = node.querySelector('.rr-quiz-body');
        body.innerHTML = '';
        ['.rr-quiz-foot', '.rr-quiz-intro', '.rr-quiz-keys'].forEach(function (selector) {
            var part = node.querySelector(selector);
            if (part) {
                part.hidden = true;
            }
        });
        var label = el('p', 'rr-quiz-working', t('quiz.working'));
        label.id = 'rr-quiz-working';
        // The button that had the focus is gone: screen readers are told what is happening instead.
        label.setAttribute('role', 'status');
        body.appendChild(label);
        var bar = el('div', 'rr-quiz-bar');
        bar.setAttribute('role', 'progressbar');
        bar.setAttribute('aria-labelledby', label.id);
        var fill = el('div', 'rr-quiz-bar-fill');
        bar.appendChild(fill);
        body.appendChild(bar);
        // Creeps toward the end while waiting; the real end sets it to 100%.
        setTimeout(function () { fill.style.width = '90%'; }, 50);
    }

    function quizKey(e) {
        if (!quiz.open || !quiz.node) {
            return;
        }

        var key = e.key;
        if (key === 'Tab') {
            // Focus stays inside the dialog.
            var all = Array.prototype.filter.call(quiz.node.querySelectorAll('button'), function (b) {
                return !b.disabled && !(b.closest && b.closest('[hidden]'));
            });
            if (all.length) {
                var index = all.indexOf(document.activeElement);
                var next = e.shiftKey ? (index <= 0 ? all.length - 1 : index - 1) : (index === all.length - 1 ? 0 : index + 1);
                all[next].focus();
            }

            // With nothing to focus (the progress bar) the focus stays where it is, never on the page behind.
            e.preventDefault();
            e.stopPropagation();
            return;
        }

        if (e.ctrlKey || e.altKey || e.metaKey) {
            return;
        }

        var handled = true;
        try {
            if (key === 'Escape') {
                quizLater();
            } else if (key === 'u' || key === 'U') {
                quizUndo();
            } else if (key === '1' || key === '2' || key === '3' || key === '4') {
                quizAnswer(String(LEVELS[Number(key) - 1].value));
            } else if (key === '5') {
                quizAnswer('unseen');
            } else {
                handled = false;
            }
        } catch (err) {
            quizFailed(err);
        }

        // Nothing typed here reaches jellyfin-web's own shortcuts behind the dialog. Keys the quiz does not use keep
        // what the browser does with them (Enter and Space on the focused button, F5, the arrows).
        e.stopPropagation();
        if (handled) {
            e.preventDefault();
        }
    }

    function addQuizMenuEntry() {
        var menu = document.getElementById('app-user-menu');
        var settings = menu && menu.querySelector('a[href="#/mypreferencesmenu"]');
        if (!BOOT.quiz || !settings || menu.querySelector('.rr-usermenu-quiz')) {
            return;
        }

        var item = settings.cloneNode(true);
        item.classList.add('rr-usermenu-quiz');
        item.setAttribute('href', '#/ratingsrecs');
        setButtonContent(item, t('quiz.retake'), QUIZ_ICON);
        item.addEventListener('click', function (e) {
            e.preventDefault();
            retakeQuiz();
        });
        settings.parentNode.insertBefore(item, settings.nextSibling);
    }

    // One part failing on an unexpected page must not stop the others: each is tried on its own and logged once.
    var failedSteps = {};

    function step(name, fn) {
        try {
            fn();
        } catch (err) {
            if (!failedSteps[name]) {
                failedSteps[name] = true;
                log(name + ' failed and is skipped:', err && err.message);
            }
        }
    }

    function scan() {
        try {
            if (!ready() || BOOT.enabled === false) {
                return;
            }

            checkUser();
            if (!state.prefs || Date.now() - state.prefsLoadedAt > PREFS_TTL_MS) {
                loadPrefs().then(function () { schedule(); });
                if (!state.prefs) {
                    return;
                }
            }

            var adapter = currentAdapter();
            var root = activePage(adapter);
            step('plugin pages route', handlePluginPagesRoute);
            step('menu entry', addMenuEntry);
            step('for you page', function () { renderForYou(root); });
            step('home rows', function () { renderHomeRows(root); });
            step('similar row', function () { renderSimilarRow(root); });
            step('item page', function () { scanDetail(adapter, root); });
            step('cards', function () { scanCards(adapter, root); });
            step('quiz', maybeOpenQuiz);
            step('quiz menu entry', addQuizMenuEntry);
        } catch (err) {
            log('unexpected error, page left unchanged:', err && err.message);
        }
    }

    var scheduled = false;

    function schedule() {
        if (scheduled) {
            return;
        }

        scheduled = true;
        setTimeout(function () {
            scheduled = false;
            scan();
        }, 80);
    }

    // Ratings are cached per page view: the open item is read again on every visit, everything else after
    // RATINGS_TTL_MS, so a rating changed on another device does not stay stale for days (docs/REVIEW.md WEB-5).
    function forgetStaleRatings() {
        var now = Date.now();
        if (now - state.ratingsAt > RATINGS_TTL_MS) {
            state.ratings = {};
            state.ratingsAt = now;
            return;
        }

        var id = idFromLocation();
        if (id && !state.pending[id]) {
            delete state.ratings[id];
        }
    }

    // The TV layout's clock and the now-playing bar change the DOM every second: changes only there never need a
    // scan (docs/REVIEW.md WEB-4).
    var CHROME_ONLY = '.skinHeader, .nowPlayingBar, .rr-toast, .rr-sr-only';

    function onMutations(records) {
        for (var i = 0; i < records.length; i++) {
            var target = records[i].target;
            if (!target || !target.closest || !target.closest(CHROME_ONLY)) {
                schedule();
                return;
            }
        }
    }

    // A popup left open would float over the next page (docs/REVIEW.md WEB-3).
    function onNavigate() {
        if (state.openWidget) {
            close(state.openWidget, false);
        }

        schedule();
    }

    function ensureStylesheet() {
        if (document.querySelector('link[href*="RatingsRecs/Web/ratings.css"]')) {
            return;
        }

        var script = document.currentScript || document.querySelector('script[src*="RatingsRecs/Web/ratings.js"]');
        if (!script || !script.src) {
            return;
        }

        var link = document.createElement('link');
        link.rel = 'stylesheet';
        link.href = script.src.replace(/ratings\.js(\?.*)?$/, 'ratings.css$1');
        document.head.appendChild(link);
    }

    function start() {
        try {
            ensureStylesheet();
            liveRegion();
            new MutationObserver(onMutations).observe(document.body, { childList: true, subtree: true });
            document.addEventListener('viewshow', function () {
                state.homeStale = true;
                state.waitUntil = {};
                state.retries = {};
                forgetStaleRatings();
                onNavigate();
            }, true);
            window.addEventListener('hashchange', onNavigate);
            window.addEventListener('popstate', onNavigate);
            schedule();
            log('loaded, version ' + (BOOT.version || '?'));
        } catch (err) {
            log('could not start:', err && err.message);
        }
    }

    window.__ratingsRecs = { version: BOOT.version, scan: scan };
    ensureStylesheet();
    if (document.body) {
        start();
    } else {
        document.addEventListener('DOMContentLoaded', start);
    }
})();
