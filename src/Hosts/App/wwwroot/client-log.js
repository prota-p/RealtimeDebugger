// Sends JavaScript failures in the browser (uncaught exceptions, console.error / console.warn) to the debugger's log (the receiving endpoint is BrowserConsoleLog).
// In Blazor Server, failures on the JS side do not appear in the server log, so they are gathered into one endpoint. The number of entries per page and the length of one entry are limited.
(function () {
    var sent = 0;
    var limit = 50;

    function post(kind, detail) {
        if (sent++ >= limit) {
            return;
        }
        try {
            var body = JSON.stringify({ kind: kind, url: location.href, detail: String(detail).slice(0, 4000) });
            if (navigator.sendBeacon) {
                navigator.sendBeacon('_rtd/client-log', new Blob([body], { type: 'application/json' }));
            } else {
                fetch('_rtd/client-log', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: body, keepalive: true });
            }
        } catch (_) {
            // Keeps the diagnostic endpoint from breaking the page.
        }
    }

    function describe(args) {
        return Array.prototype.map.call(args, function (a) {
            try {
                return typeof a === 'string' ? a : (a && a.stack) || JSON.stringify(a);
            } catch (_) {
                return String(a);
            }
        }).join(' ');
    }

    window.addEventListener('error', function (e) {
        var where = (e.filename || '') + ':' + (e.lineno || 0) + ':' + (e.colno || 0);
        post('error', (e.message || '') + '\n' + ((e.error && e.error.stack) || where));
    });

    window.addEventListener('unhandledrejection', function (e) {
        var reason = e.reason;
        post('unhandledrejection', (reason && reason.stack) || String(reason));
    });

    // What the CSP (UiPortAccessPolicy) blocked appears only in the browser console. This makes a screen broken by the blocking noticeable from the log.
    document.addEventListener('securitypolicyviolation', function (e) {
        post('csp', e.violatedDirective + ' blocked ' + (e.blockedURI || '(inline)') + ' at ' + (e.sourceFile || '') + ':' + (e.lineNumber || 0));
    });

    ['error', 'warn'].forEach(function (level) {
        var original = console[level];
        console[level] = function () {
            post('console.' + level, describe(arguments));
            return original.apply(console, arguments);
        };
    });
})();
