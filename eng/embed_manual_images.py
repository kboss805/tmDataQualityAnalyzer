"""Embed docs/manual_images/processed/*.png into the two manuals: assets/usermanual.html
(the base manual, compiled into the exe) and UserManual.html (the full one, with the
walkthroughs from docs/manual/walkthroughs.html).

Called by eng/build_manual.ps1, which renders the figures from the application
and downscales them first - run that rather than this directly.

The manual is an embedded resource of the application: it gets written to a temp
directory and opened in the default browser, so relative image paths would not
resolve. Every figure is therefore a base64 data URI, keeping the manual one
self-contained file.

Idempotent: it strips any figures and figure CSS already present before inserting
fresh ones, so it can run repeatedly against the manual in place. That matters
because the COMMITTED manual already contains embedded figures - regenerating from
it must not double them - and because prose edits between runs must survive.
"""
import io, base64, os, re

SRC = 'docs/manual_images/processed'
VER = 'src/core/include/constants.h'
WALK = 'docs/manual/walkthroughs.html'

# TWO outputs from ONE source, so they cannot drift:
#   BASE - compiled into the exe as an embedded resource. ALWAYS present, in the installer
#          and the portable ZIP alike, and impossible to delete. That is what makes
#          "the user always has a manual" a structural guarantee rather than
#          something the installer has to uphold.
#   FULL - shipped as an installed file, offered as an optional installer task. It is
#          the base document PLUS the task walkthroughs and their figures.
#
# The walkthrough prose lives in docs/manual/walkthroughs.html and is spliced into
# FULL only, so the two documents genuinely differ - which is what the installer's
# optional-manual choice needed before it could be released.
BASE = 'assets/usermanual.html'
FULL = 'UserManual.html'

# The figures are rendered from the application by TmDq.App.Tests' ManualFiguresTests (plan step 4.9), which
# eng\build_manual.ps1 runs first; each test checks what its figure's caption here says.

def app_version():
    """Read the version from AppVersion in constants.h - the single source of truth.

    Previously this script carried a literal old->new version replacement, which
    silently stopped matching the moment the manual already held the new string, so
    a regenerated manual kept whatever version it had. Deriving it means a release
    bump cannot leave the manual behind.
    """
    src = io.open(VER, encoding='utf-8').read()
    nums = [re.search(r'k%s\s*=\s*(\d+)' % k, src) for k in ('Major', 'Minor', 'Patch')]
    if not all(nums):
        raise SystemExit('could not parse AppVersion from %s' % VER)
    return '.'.join(m.group(1) for m in nums)

PLACED = set()   # every capture this run embeds, for the coverage check below


def fig(fname, caption, alt):
    PLACED.add(fname)
    with open(os.path.join(SRC, fname), 'rb') as f:
        b64 = base64.b64encode(f.read()).decode('ascii')
    return ('\n<figure>\n  <img alt="%s" src="data:image/png;base64,%s">\n'
            '  <figcaption>%s</figcaption>\n</figure>\n' % (alt, b64, caption))

s = io.open(BASE, encoding='utf-8').read()

# --- strip previously embedded figures so this is idempotent ---------------
before = s.count('<figure>')
s = re.sub(r'\n?<figure>.*?</figure>\n', '', s, flags=re.S)
s = re.sub(r'  figure \{.*?font-style: italic; \}\n', '', s, flags=re.S)
if before:
    print('stripped %d existing figure(s)' % before)

# --- styling --------------------------------------------------------------
old = "  nav ul { list-style: none; padding-left: 0; columns: 2; }"
new = """  figure { margin: 1.2rem 0; padding: 0; }
  figure img {
    display: block; max-width: 100%; height: auto;
    border: 1px solid var(--line); border-radius: 6px;
  }
  figcaption { color: var(--muted); font-size: .9em; margin-top: .45rem; font-style: italic; }
  nav ul { list-style: none; padding-left: 0; columns: 2; }"""
assert old in s; s = s.replace(old, new, 1)

# --- version, derived from constants.h so it cannot go stale ---------------
_v = app_version()
s, n_sub = re.subn(r'(<p class="subtitle">User Manual — Version )[0-9.]+(</p>)',
                   r'\g<1>%s\g<2>' % _v, s, count=1)
s, n_foot = re.subn(r'(This manual describes\s+version )[0-9.]+\.',
                    r'\g<1>%s.' % _v, s, count=1)
if not (n_sub and n_foot):
    raise SystemExit('version markers not found in %s (subtitle=%d footer=%d)'
                     % (BASE, n_sub, n_foot))
print('version set to %s' % _v)

# --- figures, in document order -------------------------------------------
def after(anchor, block):
    global s
    assert anchor in s, 'anchor missing: %r' % anchor[:60]
    s = s.replace(anchor, anchor + block, 1)

def before(anchor, block):
    global s
    assert anchor in s, 'anchor missing: %r' % anchor[:60]
    s = s.replace(anchor, block + anchor, 1)

after('<p>Each PCM channel row in the Configure Streams dialog has:</p>',
      fig('configure-streams-dialog.png',
          'The Configure Streams dialog. Each row is one PCM channel; the Ready column confirms a '
          'stream is fully configured before you press Process.',
          'Configure Streams dialog listing four PCM channels with Process, Mode, Configure and Ready columns'))

after('Load and Save (a template keeps these settings).</p>',
      fig('ber-setup-dialog.png',
          'A Bit Error Rate stream’s dialog, on PRN15.',
          'The Bit Error Rate setup dialog with Pattern PRN15, Data Rate, Average Period, Derandomize and Invert Data'))

after('template keeps these settings). Nothing is detected: enter what the receiver was set to send.</p>',
      fig('dqe-setup-dialog.png',
          'A DQM/DQE stream’s dialog, on the standard’s sync word and payload size.',
          'The DQM/DQE setup dialog with Sync Word FAC4, Payload Size 4096 bits, Data Rate, Average Period and Invert '
          'Data'))

after('<p>Right-click anywhere on the chart. Entries stay disabled until something is on the plot: '
      'a processed recording or an imported CSV.</p>',
      fig('context-menu.png',
          'The plot’s right-click menu — every plot control lives here. Entries that need more than '
          'one loaded file, such as Plot File, stay disabled until they apply.',
          'The plot right-click menu open over a chart, showing Set Plot Title, Plot File, Remove Files, Clear Plot, '
          'View Mode (V), Customize View, Show Legend, Readout, X Axis, Y Axes and Reset View')
    + fig('customize-view-submenu.png',
          'Customize View, opened: three ways to change how the series look. <strong>Manual Override…</strong> is the '
          'dialog above. <strong>Auto Color</strong> gives the streams shown the most different colors the palette '
          'has. <strong>Reset Colors…</strong> gives every series the color it was first plotted with, after asking.',
          'The Customize View submenu open beside the plot right-click menu, showing Manual Override, Auto Color and '
          'Reset Colors')
    + fig('y-axes-submenu.png',
          'Y Axes, opened. Either end of either axis can be pinned, and a limit left alone still '
          'scales to the data — so setting only the left minimum to 98 spreads a set of streams '
          'that all sit near 100% across the whole plot instead of overlapping in one line at the '
          'top. Reset returns all four to automatic.',
          'The Y Axes submenu open beside the plot right-click menu, showing Set Left Min, '
          'Set Left Max, Set Right Min, Set Right Max and Reset'))

after('stays flat at zero in the Missed Frames view.</p>',
      fig('lock-plot-legend.png',
          'Lock&nbsp;% view. These streams hold near 100% and then drop vertically to zero at loss '
          'of lock — the sharp cliffs are the events worth investigating. The legend names each '
          'stream, and there is no SNR scale on the right because this file carries none.',
          'Frame sync lock percentage plot with two streams near 100 percent, one dropping vertically to zero')
    + fig('missed-frames-plot-legend.png',
          'The same streams in <strong>Missed Frames</strong> view (press <kbd>V</kbd>, or use the '
          'on-chart button, to switch). Each vertical rise is frames lost at one of those cliffs; a '
          'flat line means no frames were missed.',
          'Accumulated missed frames plot showing step increases where lock was lost'))

after('export writes BEP as the probability itself (<code>1.000000e-08</code>), and the import reads it back.</p>',
      fig('bep-plot-legend.png',
          'One link recorded both ways while its signal fades and comes back, one-second windows: CH-01 as Frame '
          'Sync Lock, and CH-02, the same bits with the receiver\'s DQE headers, as DQM/DQE. BEP reads '
          'on the left and lock&nbsp;% on the right. CH-02\'s BEP worsens for most of a minute before CH-01 misses '
          'its first frame, and at its worst is about one bit in twenty.',
          'Plot of one lock percentage stream and one BEP stream over a signal fade: the BEP falls from 1e-12 long '
          'before the lock percentage drops from 100, BEP on the left axis and lock percentage on the right')
    + fig('bit-errors-plot-legend.png',
          'The same fade in <strong>Estimated Bit Errors</strong> view (press <kbd>V</kbd>; with both kinds '
          'plotted it steps through three views): CH-02\'s running total of BEP times payload bits. It is flat '
          'while the link is clean and climbs steeply through the worst of the fade.',
          'Accumulated estimated bit errors plot, flat, then rising steeply to about four million, then flat'))

after('CSV export writes both, and the import reads them back.</p>',
      fig('ber-plot-legend.png',
          'One link measured and estimated while its signal fades and comes back, one-second windows: CH-01 as Bit '
          'Error Rate, every bit checked against PRN15, and CH-02, the same bits with the receiver\'s DQE headers, as '
          'DQM/DQE. Through the fade the two lie together, and their running totals, about 3.9 million bit errors, end '
          'within 1% of each other. Either side of it CH-01 lies flat at 2e-7, one error in a window\'s five million '
          'bits: it had none, and could show no less, where the receiver\'s estimate goes on toward 1e-12.',
          'Plot of a counted bit error rate and a receiver\'s BEP on one axis: the two overlie through a signal fade, '
          'and outside it the counted rate is flat at 2e-7 while the BEP is near 1e-12'))

after('picks another. Press <strong>Strip</strong>.</li>\n</ol>\n',
      fig('strip-dialog.png',
          'Strip DQM/DQE Header on a test recording: channel 3 checked, with its blocks\' payload size typed, and the '
          'output beside the recording.',
          'The Strip DQM/DQE Header dialog listing four PCM channels with a Sync Word and Payload Size each, channel 3 '
          'checked, and the output file with Browse'))

after('to the nearest calibrated step rather than extrapolating.</p>',
      fig('snr-plot-uncalibrated.png',
          'An AGC step sweep <strong>without</strong> a calibration profile: the steps are uneven '
          'and the channels sit slightly apart, because raw counts are only being scaled linearly.',
          'Receiver SNR staircase without calibration, showing uneven step heights and offset channels')
    + fig('snr-plot-calibrated.png',
          'The same sweep <strong>with</strong> a non-linear calibration profile attached: the steps '
          'are evenly spaced and reach the injected levels, topping out at 60&nbsp;dB. Comparing '
          'these two is the quickest way to confirm a calibration actually took.',
          'Receiver SNR staircase with calibration applied, showing evenly spaced steps reaching 60 dB'))

# --- reference-section figures ---------------------------------------------
# These illustrate the reference sections rather than the walkthroughs, which is
# why they were captured but initially never placed. Each is anchored on existing
# prose; after()/before() assert the anchor, so a reworded paragraph breaks the
# build instead of quietly losing a figure.

after('<h2 id="getting-started">1. Getting started</h2>',
      fig('walk-app-01-hamburger.png',
          'The application menu. Every command lives here, in four submenus: File, Import/Export, '
          'Settings (the Light and Dark themes) and Help. File is open here. Entries needing loaded '
          'data stay grayed out until they apply.',
          'The hamburger menu open, showing the File, Import/Export, Settings and Help submenus, '
          'with the File submenu open beside it'))

# The installer's page is not a figure: no headless render can make it, and the prose says the same in words.

# Customize View has TWO tabs and both are shown here, in tab order. The SNR tree
# was previously in the walkthroughs only - and the walkthroughs are an OPTIONAL
# install, so a user who declined them saw only half of the dialog. The base manual
# is the one compiled into the exe and cannot be declined, which is the same reason
# v2.12.1 moved the receiver SNR field descriptions into it.
after('<h2 id="plot">3. Working with the plot</h2>',
      fig('walk-cust-01-lock-tab.png',
          'Customize View, on the Frame Sync Lock Streams tab: one row per stream with its color and an '
          'editable name. Hiding a stream here removes it from the plot without reprocessing.',
          'Customize View dialog on the Frame Sync Lock Streams tab listing two streams')
    + fig('walk-cust-02-snr-tree.png',
          'The same dialog on the Receiver SNR Streams tab. Telemetry Stream Group picks the stream. '
          'Channels are grouped under their receiver, each with a box beside its color to name it, '
          'and a group toggle shows a partial state when only some of its channels are visible - '
          'which is how a 48-channel file is narrowed to the few receivers worth looking at.',
          'Customize View dialog on the Receiver SNR Streams tab showing a collapsible '
          'receiver and channel tree')
    + fig('walk-cust-03-recolor.png',
          'Choosing a series color, from its color in Customize View (on the Receiver SNR Streams tab, a '
          'receiver\'s color swatch). Custom names (a receiver\'s too) and colors are what a processing template '
          'carries between files.',
          'The color picker dialog for choosing a plot series color'))

after('are not touched: process them again to bring them back.',
      fig('remove-files-dialog.png',
          'Remove Files over a batch of three recordings. The file you were viewing starts checked; check any others '
          'to drop with it, and the button says how many go. A list longer than about ten files scrolls.',
          'The Remove Files dialog listing three recordings with checkboxes, two of them checked, a Select All box '
          'reading 2 of 3, and a Remove 2 Files button'))

after('<h3>Navigating</h3>',
      fig('walk-app-03-time-window.png',
          'Set Time Window takes a start and stop as DDD:HH:MM:SS. Values outside the recording '
          'are clamped to its range, and the clamp is noted in the log.',
          'Set Time Window dialog with start and stop times entered'))

after('<h2 id="interface">7. Interface &amp; settings</h2>',
      fig('walk-err-01-log-error.png',
          'The log sidebar. Errors appear in red and warnings in amber among the normal progress '
          'messages - here the same recording as above with CH-04 switched on as well. It found no '
          'frame sync, which is why only two of the three streams reached the plot.',
          'The application showing the log sidebar with a red error message among progress lines')
    + fig('walk-theme-01-light-plot.png',
          'The light theme. The choice persists between sessions and applies to every window, '
          'dialog and plot.',
          'A frame sync lock plot rendered in the light theme'))

# The legend-toggle bullet is the one place where the with/without contrast is the
# point, rather than incidental to whatever else the figure illustrates.
after('      sessions, and hidden legends are also left out of exported images.</li>\n',
      fig('lock-plot-legend.png',
          'The Frame Sync Series legend, at the top left of the plot area — one row per visible series, draggable '
          'anywhere inside the chart.',
          'Plot with the Frame Sync Series legend overlay visible in the top-left corner')
    + fig('lock-plot.png',
          'The same plot with the legends hidden - right-click the chart and use <strong>Show Legend</strong>, or '
          'press <kbd>L</kbd>. Hidden legends are also left out of exported images.',
          'The same plot with the legend overlay hidden'))

# The antenna log's figures (US10.0): the log itself and Customize View's tree for it, before the paragraph on joining
# a plot. Anchored on the paragraph they precede, as every figure here is.
before('<p><strong>A log joins the plot instead of replacing it.</strong>',
       fig('walk-csv-02-antenna-plot.png',
           'An antenna log of 30 streams imported into an empty plot, here the whole of its 41 minutes: the 30 '
           'combined (C) series, one hue per stream (the hues repeat after 15), dotted as all Receiver SNR '
           'is, on the Receiver SNR scale. The legend is hidden so that the scale shows; with it, each row reads '
           'Stream n C.',
           'Plot of 30 phased array antenna SNR series with the Receiver SNR scale on the right')
     + fig('walk-csv-03-customize.png',
           'Customize View on the log, on the Receiver SNR Streams tab: the antenna\'s SCU, then its streams, each '
           'with a box beside its color to rename it, one expanded to its H, V and C series. Only C is shown at first, '
           'so the stream\'s box is part-set.',
           'Customize View dialog on the Receiver SNR Streams tab showing the SCU1 group with Stream 1 expanded to H, '
           'V and C'))

# Placed immediately before the heading of the section's first subsection, which is where the dialog is described:
# "Each of the three outputs has its own check box and its own filename" is the paragraph above it. (It was once
# placed at the end of the section, and the antenna log's text now ends that.)
before('<h3>What each output contains</h3>',
       fig('export-dialog.png',
           'The export dialog. Each output has its own check box and filename, so you can produce '
           'any combination — image, data, log — in a single action.',
           'Export dialog with separate check boxes and filename fields for image, CSV and log output'))

io.open(BASE, 'w', encoding='utf-8', newline='\n').write(s)
print('base manual : %-24s %5.0f KB, %d figures'
      % (BASE, len(s.encode('utf-8'))/1024, s.count('<figure>')))

# --- full manual = base + walkthroughs ------------------------------------
# Built from the SAME document object, never hand-copied - two manuals maintained
# as two documents would drift, and shipped-doc drift is this project's most
# repeated failure.
#
# The prose lives in docs/manual/walkthroughs.html rather than in this script, so
# it can be edited as HTML. Figure placeholders there are expanded here, which is
# what keeps the walkthroughs' figures on the same base64 pipeline as the rest.
full = s

def expand_figures(fragment):
    """Replace {{FIG:file|caption|alt}} placeholders with embedded <figure> blocks."""
    def sub(m):
        parts = m.group(1).split('|')
        if len(parts) != 3:
            raise SystemExit('bad FIG placeholder (need file|caption|alt): %r' % m.group(1))
        fname, caption, alt = (x.strip() for x in parts)
        if not os.path.exists(os.path.join(SRC, fname)):
            raise SystemExit('walkthrough figure not found: %s' % fname)
        return fig(fname, caption, alt)
    out, n = re.subn(r'\{\{FIG:([^}]+)\}\}', sub, fragment)
    print('walkthrough figures expanded: %d' % n)
    return out

if os.path.exists(WALK):
    fragment = io.open(WALK, encoding='utf-8').read()
    # Drop the fragment's own HTML comment header - it is guidance for whoever
    # edits the file, not manual content.
    fragment = re.sub(r'^\s*<!--.*?-->\s*', '', fragment, count=1, flags=re.S)
    fragment = expand_figures(fragment)

    # Number the walkthrough headings 1..N in document order. They are written
    # WITHOUT numbers in the fragment so that adding or reordering a section cannot
    # leave a stale number behind, and so the shift applied to the reference
    # sections below is derived from reality rather than kept in sync by hand.
    walk_ids = re.findall(r'<h2 id="(walk-[a-z-]+)">', fragment)
    for n, wid in enumerate(walk_ids, start=1):
        fragment = fragment.replace('<h2 id="%s">' % wid,
                                    '<h2 id="%s">%d. ' % (wid, n), 1)

    # The walkthroughs take 1..N ahead of the reference sections, so those shift by N -
    # in the nav AND in each heading, or the two disagree and the contents list stops
    # matching the document.
    #
    # The number pattern is \d+ rather than a fixed range: it was [1-8] when there were
    # eight reference sections, which meant adding a ninth silently left it unshifted -
    # numbered 9 in a full manual whose other sections had moved into the teens. A
    # counted range here is a trap that springs the next time someone writes a section.
    SHIFT = len(walk_ids)
    def renumber(text):
        text = re.sub(r'(<li><a href="#[a-z-]+">)(\d+)\. ',
                      lambda m: '%s%d. ' % (m.group(1), int(m.group(2)) + SHIFT), text)
        text = re.sub(r'(<h2 id="[a-z-]+">)(\d+)\. ',
                      lambda m: '%s%d. ' % (m.group(1), int(m.group(2)) + SHIFT), text)
        return text
    full = renumber(full)

    # Contents entries for the new sections, ahead of the renumbered ones.
    # Two-space indent to match the existing entries; the nav is hand-formatted.
    walk_nav = ''.join(
        '  <li><a href="#%s">%s</a></li>\n' % (wid, title) for wid, title in
        re.findall(r'<h2 id="(walk-[a-z-]+)">([^<]+)</h2>', fragment))
    if not walk_nav:
        raise SystemExit('no <h2 id="walk-..."> sections found in %s' % WALK)

    nav_anchor = '<ul>\n  <li><a href="#getting-started">'
    if nav_anchor not in full:
        raise SystemExit('contents list anchor not found - has the nav markup changed?')
    full = full.replace(nav_anchor, '<ul>\n' + walk_nav + '  <li><a href="#getting-started">', 1)

    # ...and the sections themselves, ahead of the first reference heading.
    body_anchor = '<h2 id="getting-started">'
    full = full.replace(body_anchor, fragment.rstrip() + '\n\n' + body_anchor, 1)

# --- every registered capture must actually appear somewhere ------------------
# A capture can be placed two ways - a fig() call here, or a {{FIG:}} placeholder in
# the walkthroughs - so checking only one of them reports figures as orphaned when
# they are not. Both funnel through fig(), which is why PLACED is collected there.
#
# Only meaningful once the walkthroughs have been expanded, since they place most of
# the captures; without that file this would flag every walkthrough figure.
if os.path.exists(WALK):
    have = {f for f in os.listdir(SRC) if f.lower().endswith('.png')}
    unplaced = sorted(have - PLACED)
    if unplaced:
        raise SystemExit(
            'these captures are processed but appear in neither manual:\n  '
            + '\n  '.join(unplaced)
            + '\nAdd a fig() call here or a {{FIG:}} placeholder in %s, '
              'or delete the capture.' % WALK)
    print('figure coverage: %d/%d captures placed' % (len(PLACED), len(have)))

io.open(FULL, 'w', encoding='utf-8', newline='\n').write(full)
print('full manual : %-24s %5.0f KB, %d figures%s'
      % (FULL, len(full.encode('utf-8'))/1024, full.count('<figure>'),
         '  (identical to base - no walkthroughs yet)' if full == s else ''))
