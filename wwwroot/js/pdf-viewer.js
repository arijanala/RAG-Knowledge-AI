/*
 * Minimal PDF viewer used by /viewer. pdf.js is the only external dependency;
 * if it cannot be loaded the page falls back to the browser's native viewer.
 */
(function () {
    'use strict';

    var PDFJS = 'https://cdnjs.cloudflare.com/ajax/libs/pdf.js/3.11.174/pdf.min.js';
    var WORKER = 'https://cdnjs.cloudflare.com/ajax/libs/pdf.js/3.11.174/pdf.worker.min.js';
    var loadPromise = null;
    var sequence = 0;

    function loadScript(src) {
        return new Promise(function (resolve, reject) {
            var s = document.createElement('script');
            s.src = src;
            s.onload = resolve;
            s.onerror = function () { reject(new Error('Could not load ' + src)); };
            document.head.appendChild(s);
        });
    }

    function ensurePdfJs() {
        if (window.pdfjsLib) {
            window.pdfjsLib.GlobalWorkerOptions.workerSrc = WORKER;
            return Promise.resolve(window.pdfjsLib);
        }
        if (!loadPromise) {
            loadPromise = loadScript(PDFJS).then(function () {
                if (!window.pdfjsLib) throw new Error('pdf.js did not initialise');
                window.pdfjsLib.GlobalWorkerOptions.workerSrc = WORKER;
                return window.pdfjsLib;
            });
        }
        return loadPromise;
    }

    function nativeFallback(host, url, page) {
        host.innerHTML = '';
        var frame = document.createElement('iframe');
        frame.className = 'pdf-frame';
        frame.src = url + '#page=' + page;
        host.appendChild(frame);
    }

    function showError(host, message, url) {
        host.innerHTML = '';
        var box = document.createElement('div');
        box.className = 'alert error';
        box.textContent = message;
        var link = document.createElement('a');
        link.href = url;
        link.target = '_blank';
        link.rel = 'noopener noreferrer';
        link.textContent = 'Open the PDF directly';
        host.appendChild(box);
        host.appendChild(link);
    }

    function normalize(value) {
        return (value || '').replace(/\s+/g, ' ').trim();
    }

    function overlappingItems(items, quote) {
        var needle = normalize(quote).toLowerCase();
        if (!needle) return [];

        var parts = [];
        var offset = 0;
        for (var i = 0; i < items.length; i++) {
            var text = normalize(items[i].str);
            if (!text) continue;
            parts.push({ item: items[i], text: text, start: offset + 1, end: offset + 1 + text.length });
            offset += text.length + 1;
        }

        var joined = parts.map(function (p) { return p.text; }).join(' ').toLowerCase();
        var from = joined.indexOf(needle);
        if (from < 0) return [];
        var to = from + needle.length;
        return parts.filter(function (p) { return p.start < to && p.end > from; });
    }

    function highlightQuote(lib, page, viewport, quote, layer) {
        if (!quote) return Promise.resolve();
        return page.getTextContent().then(function (content) {
            var matches = overlappingItems(content.items, quote);
            matches.forEach(function (match) {
                var transform = lib.Util.transform(viewport.transform, match.item.transform);
                var fontHeight = Math.hypot(transform[2], transform[3]) || 10;
                var box = document.createElement('div');
                box.className = 'pdf-highlight';
                box.style.left = transform[4] + 'px';
                box.style.top = (transform[5] - fontHeight) + 'px';
                box.style.width = Math.max(2, match.item.width * viewport.scale) + 'px';
                box.style.height = (fontHeight * 1.2) + 'px';
                layer.appendChild(box);
            });
        });
    }

    function show(options) {
        var host = document.getElementById('pdf-host');
        if (!host) return Promise.resolve();

        var token = ++sequence;
        var url = options.url;
        var requestedPage = Math.max(1, Number(options.page) || 1);
        host.innerHTML = '<p class="muted">Loading document…</p>';

        return ensurePdfJs().then(function (lib) {
            if (token !== sequence) return;
            return lib.getDocument(url).promise.then(function (pdf) {
                if (token !== sequence) return;

                var current = Math.min(requestedPage, pdf.numPages);
                var scale = 1.25;

                host.innerHTML =
                    '<div class="pdf-toolbar">' +
                    '<button type="button" class="btn secondary" id="pdf-prev">Prev</button>' +
                    '<span id="pdf-label" class="muted"></span>' +
                    '<button type="button" class="btn secondary" id="pdf-next">Next</button>' +
                    '<button type="button" class="btn secondary" id="pdf-zoom-out">−</button>' +
                    '<button type="button" class="btn secondary" id="pdf-zoom-in">+</button>' +
                    '</div>' +
                    '<div class="pdf-stage"><div class="pdf-page">' +
                    '<canvas id="pdf-canvas"></canvas><div id="pdf-highlights"></div>' +
                    '</div></div>';

                var canvas = document.getElementById('pdf-canvas');
                var layer = document.getElementById('pdf-highlights');

                function render(n) {
                    if (token !== sequence) return Promise.resolve();
                    current = Math.max(1, Math.min(n, pdf.numPages));
                    return pdf.getPage(current).then(function (page) {
                        if (token !== sequence) return;
                        var viewport = page.getViewport({ scale: scale });
                        canvas.width = Math.floor(viewport.width);
                        canvas.height = Math.floor(viewport.height);
                        canvas.style.width = viewport.width + 'px';
                        canvas.style.height = viewport.height + 'px';
                        layer.style.width = viewport.width + 'px';
                        layer.style.height = viewport.height + 'px';
                        layer.innerHTML = '';

                        document.getElementById('pdf-label').textContent =
                            'Page ' + current + ' / ' + pdf.numPages;

                        return page.render({ canvasContext: canvas.getContext('2d'), viewport: viewport }).promise
                            .then(function () { return highlightQuote(lib, page, viewport, options.quote, layer); });
                    });
                }

                document.getElementById('pdf-prev').addEventListener('click', function () { render(current - 1); });
                document.getElementById('pdf-next').addEventListener('click', function () { render(current + 1); });
                document.getElementById('pdf-zoom-in').addEventListener('click', function () { scale = Math.min(3, scale + 0.25); render(current); });
                document.getElementById('pdf-zoom-out').addEventListener('click', function () { scale = Math.max(0.5, scale - 0.25); render(current); });

                return render(current);
            }).catch(function (err) {
                if (token !== sequence) return;
                showError(host, 'Could not render this PDF: ' + err.message, url);
            });
        }).catch(function () {
            if (token !== sequence) return;
            nativeFallback(host, url, requestedPage);
        });
    }

    window.pdfViewer = { show: show };
})();
