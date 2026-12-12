"""Run the published binaries, including the four live Glassmorphism DWM materials."""
from pathlib import Path
import argparse
import ctypes
import json
import shutil
import subprocess
import time
from uuid import uuid4
from ctypes import wintypes
from control import send
from PIL import ImageGrab

parser = argparse.ArgumentParser()
parser.add_argument('--isolated', action='store_true', help='Use the test profile alongside another running copy')
parser.add_argument('--shared-dotnet', action='store_true', help='Test the build that uses a shared .NET runtime')
parser.add_argument('--frontend-only', action='store_true', help='Test the settings UI against a local fixture')
args = parser.parse_args()
ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / 'artifacts/qa/v0.2.20'
APP = ROOT / 'release/RabbitHouse-Cocoa-v0.2.20'
if args.shared_dotnet:
    OUT /= 'shared-dotnet'
    APP = APP.with_name(APP.name + '-shared-dotnet')
RUNTIME = APP / 'runtime'
LAUNCHER = APP / 'Cocoa.Desktop.exe'
FRONTEND = RUNTIME / 'Cocoa.Settings.exe'
DOTNET = ROOT / '.tools/dotnet/dotnet.exe'
if not DOTNET.is_file():
    DOTNET = shutil.which('dotnet.exe')
    if not DOTNET:
        parser.error('The .NET SDK is required to run the window test fixture.')
PROBE = ROOT / 'tests/Cocoa.WindowProbe/bin/Debug/net10.0-windows/Cocoa.WindowProbe.dll'
OUT.mkdir(parents=True, exist_ok=True)
checks=[]
def check(name,value):
    checks.append({'name':name,'pass':bool(value)})
    print(('PASS ' if value else 'FAIL ')+name,flush=True)

user32=ctypes.WinDLL('user32',use_last_error=True)
user32.FindWindowW.argtypes=[wintypes.LPCWSTR,wintypes.LPCWSTR];user32.FindWindowW.restype=wintypes.HWND
user32.PostMessageW.argtypes=[wintypes.HWND,wintypes.UINT,wintypes.WPARAM,wintypes.LPARAM]
user32.GetWindowThreadProcessId.argtypes=[wintypes.HWND,ctypes.POINTER(wintypes.DWORD)]
user32.GetForegroundWindow.restype = wintypes.HWND
user32.IsIconic.argtypes = [wintypes.HWND]
user32.IsWindowVisible.argtypes = [wintypes.HWND]
user32.ShowWindowAsync.argtypes = [wintypes.HWND, ctypes.c_int]
user32.SetForegroundWindow.argtypes = [wintypes.HWND]
user32.GetWindowRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
user32.GetCursorPos.argtypes = [ctypes.POINTER(wintypes.POINT)]
user32.SetCursorPos.argtypes = [ctypes.c_int, ctypes.c_int]
user32.WindowFromPoint.argtypes = [wintypes.POINT]
user32.WindowFromPoint.restype = wintypes.HWND
user32.GetWindow.argtypes = [wintypes.HWND, wintypes.UINT]
user32.GetWindow.restype = wintypes.HWND
user32.SetWindowPos.argtypes = [wintypes.HWND, wintypes.HWND, ctypes.c_int, ctypes.c_int,
                               ctypes.c_int, ctypes.c_int, wintypes.UINT]
window_visitor = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
user32.EnumWindows.argtypes = [window_visitor, wintypes.LPARAM]
user32.GetWindowTextW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))

def fixture_window(title, process):
    hwnd = user32.FindWindowW(None, title)
    pid = wintypes.DWORD()
    if hwnd:
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
    return hwnd if pid.value == process.pid else None

def start_visible(arguments):
    startup = subprocess.STARTUPINFO()
    startup.dwFlags = subprocess.STARTF_USESHOWWINDOW
    startup.wShowWindow = 1  # SW_SHOWNORMAL
    return subprocess.Popen(arguments, startupinfo=startup, creationflags=subprocess.CREATE_NO_WINDOW)

def close_fixture(process):
    hwnd = fixture_window('Cocoa backdrop test pattern', process)
    if hwnd:
        user32.PostMessageW(hwnd, 0x10, 0, 0)
    try:
        process.wait(timeout=4)
    except subprocess.TimeoutExpired:
        process.terminate()
        process.wait()

class Counters(ctypes.Structure):
    _fields_=[('cb',wintypes.DWORD),('PageFaultCount',wintypes.DWORD)]+[(n,ctypes.c_size_t) for n in ['PeakWorkingSetSize','WorkingSetSize','QuotaPeakPagedPoolUsage','QuotaPagedPoolUsage','QuotaPeakNonPagedPoolUsage','QuotaNonPagedPoolUsage','PagefileUsage','PeakPagefileUsage','PrivateUsage']]
kernel=ctypes.WinDLL('kernel32',use_last_error=True);psapi=ctypes.WinDLL('psapi')
kernel.OpenProcess.argtypes=[wintypes.DWORD,wintypes.BOOL,wintypes.DWORD];kernel.OpenProcess.restype=wintypes.HANDLE
kernel.GetProcessTimes.argtypes=[wintypes.HANDLE]+[ctypes.POINTER(ctypes.c_ulonglong)]*4
psapi.GetProcessMemoryInfo.argtypes=[wintypes.HANDLE,ctypes.POINTER(Counters),wintypes.DWORD]
kernel.CloseHandle.argtypes=[wintypes.HANDLE]
kernel.QueryFullProcessImageNameW.argtypes = [wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR, ctypes.POINTER(wintypes.DWORD)]

def bundled_ui_window(expected_pid=None):
    matched = 0

    @window_visitor
    def visit(hwnd, _):
        nonlocal matched
        title = ctypes.create_unicode_buffer(128)
        user32.GetWindowTextW(hwnd, title, len(title))
        if title.value != '心爱的小屋 · Rabbit House':
            return True
        pid = wintypes.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        if expected_pid is not None and pid.value != expected_pid:
            return True
        process = kernel.OpenProcess(0x1000, False, pid.value)
        if not process:
            return True
        try:
            path = ctypes.create_unicode_buffer(32768)
            length = wintypes.DWORD(len(path))
            if kernel.QueryFullProcessImageNameW(process, 0, path, ctypes.byref(length)) and Path(path.value) == FRONTEND:
                matched = hwnd
                return False
        finally:
            kernel.CloseHandle(process)
        return True

    user32.EnumWindows(visit, 0)
    return matched

def close_bundled_ui():
    hwnd = bundled_ui_window()
    if hwnd:
        user32.PostMessageW(hwnd, 0x10, 0, 0)

def fixture_covers_window(hwnd, fixture):
    current = user32.GetWindow(hwnd, 3)  # GW_HWNDPREV
    while current:
        if current == fixture:
            return True
        current = user32.GetWindow(current, 3)
    return False

def run_frontend_qa(pipe_name, *, frontend_only=False):
    proof = OUT / ('settings-frontend' if frontend_only else 'settings-release')
    proof.mkdir(exist_ok=True)
    stage_file = proof / 'backdrop-stage.json'
    fixture_args = [str(DOTNET), str(PROBE), '--material-fixture']
    if frontend_only:
        fixture_args.extend(['--settings-fixture', pipe_name])
    pattern = start_visible(fixture_args)
    frontend = None
    captured = set()
    memory = []
    started_at = time.time()
    try:
        time.sleep(.65)
        scenario = '--qa-frontend' if frontend_only else '--qa'
        frontend = start_visible([str(FRONTEND), '--pipe', pipe_name, scenario, str(proof)])
        deadline = time.monotonic() + 46
        hwnd = None
        prepared_preset = None
        while frontend.poll() is None and time.monotonic() < deadline:
            if not hwnd:
                hwnd = bundled_ui_window(frontend.pid)
            if hwnd and user32.IsIconic(hwnd):
                user32.ShowWindowAsync(hwnd, 9)  # SW_RESTORE
                time.sleep(.12)
                continue
            try:
                stage = json.loads(stage_file.read_text(encoding='utf-8'))
                preset = stage['preset']
                if hwnd and user32.IsWindowVisible(hwnd) and stage['pid'] == frontend.pid and preset not in captured:
                    fixture = fixture_window('Cocoa backdrop test pattern', pattern)
                    if prepared_preset != preset or fixture_covers_window(hwnd, fixture):
                        # Give the settings window a composed frame above the test background.
                        user32.SetWindowPos(hwnd, -1, 0, 0, 0, 0, 0x13)  # HWND_TOPMOST, no move, size or activate
                        user32.SetForegroundWindow(hwnd)
                        prepared_preset = preset
                        time.sleep(.09)
                        continue
                    x, y = stage['x'], stage['y']
                    width, height = stage['width'], stage['height']
                    popup = stage.get('popup')
                    in_view = user32.IsWindowVisible(popup) if popup else width >= 320 and height >= 250
                    if in_view:
                        bounds = (x, y, x + width, y + height)
                        capture = ImageGrab.grab(bbox=bounds, all_screens=True, include_layered_windows=True)
                        if capture.getbbox():
                            capture.save(proof / f'live-{preset}.png')
                            captured.add(preset)
                            memory.append({'page':preset, **metrics(frontend.pid)})
            except (OSError, ValueError):
                pass
            time.sleep(.06)
        frontend.wait(timeout=1)
        report = proof / 'settings-tests.json'
        if not report.is_file() or report.stat().st_mtime < started_at:
            raise RuntimeError('The settings QA run did not produce a new report')
        return frontend.returncode, json.loads(report.read_text(encoding='utf-8')), captured, memory
    finally:
        if frontend is not None and frontend.poll() is None:
            frontend.terminate()
            frontend.wait()
        close_fixture(pattern)
def metrics(pid):
    h=kernel.OpenProcess(0x1000|0x10,False,pid);c=Counters();c.cb=ctypes.sizeof(c)
    psapi.GetProcessMemoryInfo(h,ctypes.byref(c),ctypes.sizeof(c))
    t=[ctypes.c_ulonglong() for _ in range(4)];kernel.GetProcessTimes(h,*[ctypes.byref(v) for v in t]);kernel.CloseHandle(h)
    return {'at':time.time(),'cpu_seconds':(t[2].value+t[3].value)/1e7,'working_set':c.WorkingSetSize,'private_bytes':c.PrivateUsage}

def check_fullscreen(backend_pid):
    fixture = start_visible([str(DOTNET), str(PROBE)])
    title = 'Cocoa fullscreen verification'
    active = hidden = False
    activated = False
    cursor = wintypes.POINT()
    user32.GetCursorPos(ctypes.byref(cursor))
    deadline = time.monotonic() + 7
    try:
        while fixture.poll() is None and time.monotonic() < deadline:
            hwnd = fixture_window(title, fixture)
            if hwnd and user32.IsWindowVisible(hwnd):
                if user32.IsIconic(hwnd):
                    user32.ShowWindowAsync(hwnd, 9)
                elif user32.GetForegroundWindow() != hwnd and not activated:
                    activated = True
                    user32.SetForegroundWindow(hwnd)
                    if user32.GetForegroundWindow() != hwnd:
                        bounds = wintypes.RECT()
                        user32.GetWindowRect(hwnd, ctypes.byref(bounds))
                        point = wintypes.POINT(bounds.left + 200, bounds.top + 200)
                        if user32.WindowFromPoint(point) == hwnd:
                            user32.SetCursorPos(point.x, point.y)
                            user32.mouse_event(2, 0, 0, 0, 0)
                            user32.mouse_event(4, 0, 0, 0, 0)
                active |= user32.GetForegroundWindow() == hwnd
            hidden |= send(backend_pid)['FullscreenHidden']
            time.sleep(.15)
    finally:
        if fixture.poll() is None:
            fixture.terminate()
            fixture.wait()
        user32.SetCursorPos(cursor.x, cursor.y)
    return active, hidden

def check_frontend(ui_exit, ui_result, captured, *, frontend_only=False):
    check('published WPF Glassmorphism settings exits QA cleanly', ui_exit == 0)
    check('GlassToggleSwitch sends both bubble settings',
          ui_result['bubbleOff'] and ui_result['bubbleOn'] and ui_result['nativeToggleSwitchEvents'])
    check('settings navigation honors the Windows animation preference',
          ui_result['navigationTransitions'] >= 4 if ui_result['animationsEnabled'] else ui_result['navigationTransitions'] == 0)
    motion = ui_result['navigationMotion']
    check('sidebar navigation animates its indicator, right-hand title and detail in both directions',
          all(case['frames'] > 0 and case['settled'] and not case['oppositeDirection'] and
              all(case[key] == motion['enabled'] for key in ('titleMoved', 'detailMoved', 'indicatorMoved'))
              for case in (motion['forward'], motion['backward'])))
    resize = ui_result['resizeTransition']
    check('all three caption buttons fill their hover area in normal and maximized windows',
          resize['normalCaptionHover'] and resize['maximizedCaptionHover'])
    check('caption buttons and title bar maximize and restore the window at its original bounds',
          all(resize[k] for k in ('maximizeClick', 'maximized', 'restoreClick', 'restored',
                                  'captionMaximize', 'captionMaximized', 'captionRestore', 'captionRestored')))
    check('maximize and restore motion coordinate with the system preference and restore the backdrop',
          resize['maximized'] and resize['restored'] and
          resize['maximizeTint'] == resize['restoreTint'] == resize['enabled'])
    check('native caption drawing stays off across window sizes and backdrop changes',
          all(resize[k] for k in ('hiddenInNormalWindow', 'hiddenWhenMaximized', 'hiddenAfterRestore')) and
          all(material['nativeCaptionHidden'] for material in ui_result['materials']))
    check('holding the theme and material choices keeps the settings window active and the caption intact',
          all(ui_result['heldDropdowns']))
    check('the settings title bar stays intact during a native frame repaint',
          ui_result['nativeRepaintLeavesCaption'])
    check('losing and regaining focus keeps the settings title bar custom',
          ui_result['focusChangesLeaveCaption'])
    check('the upper-right and lower-left window corners have even tint in both themes',
          ui_result['evenCornerTint'] == [True, True])
    pane_motion = (ui_result['widePaneMotion'], ui_result['compactPaneMotion'])
    check('the sidebar button animates in both directions at wide and narrow sizes',
          [mode['compact'] for mode in pane_motion] == [False, True] and
          all(mode['pagePreserved'] and mode['reversal'] and
              mode['first']['opens'] != mode['second']['opens'] and
              all(step['clicked'] and step['settled'] and step['correctDirection'] and
                  (step['intermediatePositions'] >= 2 if mode['enabled'] else step['frames'] == 0) and
                  step['detailMoved'] == (mode['enabled'] and not mode['compact'])
                  for step in (mode['first'], mode['second'])) for mode in pane_motion))
    sidebar = ui_result['sidebar']
    check('rapidly changing sidebar pages keeps the mood page and its event history alive',
          sidebar['switches'] == 96 and sidebar['moodVisits'] == 36 and sidebar['historyPreserved'])
    check('navigation resets scroll and settles the final title and page after rapid switches',
          sidebar['scrollReset'] and sidebar['transitionSettled'])
    check('About lists both exact code credits', sidebar['credits'])
    check('resizing below the minimum stops at the DPI-adjusted window size',
          ui_result['sizeLimitReached'] and ui_result['minimumSize'] == ui_result['limitedSize'])
    layouts = ui_result['minimumLayouts']
    check('all six settings pages fit the minimum window with room to scroll',
          set(layouts) == {'home', 'interact', 'gallery', 'mood', 'appearance', 'about'} and
          all(layouts.values()) and {f'Minimum-{page}' for page in layouts}.issubset(captured))
    check('narrow settings window uses compact navigation and stacks behavior cards',
          ui_result['compactHome'] and 'Compact' in captured)
    check('the footer restore button invokes the command in an open narrow sidebar',
          ui_result['compactRestore'] and ui_result['restoreHiddenWhenClosed'] and 'RestoreSidebar' in captured)
    check('home layout captured in light and dark themes', {'HomeLight', 'HomeDark'}.issubset(captured))
    check('an external bubble setting updates the visible appearance switch', ui_result['externalToggleSync'])
    check('narrow gallery preserves button focus during resize', ui_result['galleryResize'] and 'GalleryCompact' in captured)
    if not frontend_only:
        check('pause and resume update the home button immediately', ui_result['livePauseCaption'])
        check('gallery offers resume and disables previews while the pet is paused', ui_result['galleryPause'])
        gallery = ui_result['galleryPreviews']
        check('gallery side-sleep button immediately starts the lying pose', gallery['Sleep'] and 'Gallery' in captured)
        check('gallery buttons trigger the new uniform, escape and device animations',
              all(gallery.get(action) for action in ['Tidy', 'TickleFlee', 'UseComputer', 'UsePhone']))
    materials = {case['preset']: case for case in ui_result['materials']}
    check('all four material selections persist and expose the window backdrop', len(materials) == 4 and
          all(case['persisted'] and 0 < case['contentAlpha'] < 255 for case in materials.values()) and
          len({case['contentAlpha'] for case in materials.values()}) == 4)
    check('material changes update cards and sidebar surfaces', len({case['cardAlpha'] for case in materials.values()}) == 4 and
          all(case['cardAlpha'] < 128 and case['paneAlpha'] < case['cardAlpha'] for case in materials.values()))
    check('the visible sidebar restore button shares the card fill and stroke across all four materials',
          len(materials) == 4 and all(case['restoreVisible'] and case['restoreUsesCardMaterial']
                                     for case in materials.values()))
    check('material controllers match the four presets', materials['Blur']['backdrop'] == 'DwmBlur' and
          materials['Acrylic']['backdrop'] == 'DwmAcrylic' and
          materials['Mica']['backdrop'] == 'DwmMica' and materials['MicaAlt']['backdrop'] == 'DwmMicaAlt' and
          materials['Blur']['nativeMaterial'] == 3 and materials['Acrylic']['nativeMaterial'] == 3 and
          materials['Mica']['nativeMaterial'] == 2 and materials['MicaAlt']['nativeMaterial'] == 4)
    check('captured four live DWM materials', set(materials).issubset(captured))
    light_materials = {case['preset']: case for case in ui_result['lightMaterials']}
    check('light materials preserve native selection with distinctly translucent surfaces',
          set(light_materials) == set(materials) and
          len({case['contentAlpha'] for case in light_materials.values()}) == 4 and
          all(case['persisted'] and case['nativeMaterial'] == materials[preset]['nativeMaterial'] and
              0 < case['contentAlpha'] <= 180 and 0 < case['paneAlpha'] < case['cardAlpha'] <= 100
              for preset, case in light_materials.items()) and
          {f'Light-{preset}' for preset in light_materials}.issubset(captured))
    check('light text and secondary text retain contrast even over a black backdrop',
          all(min(case['textContrast'], case['mutedContrast']) >= 4.5
              for case in light_materials.values()))
    check('captured the rounded popup outline with all four dark materials and light MicaAlt',
          {f'Popup-{preset}-Dark' for preset in materials}.union({'Popup-MicaAlt-Light'}).issubset(captured))
    dropdowns = ui_result['dropdownMaterials']
    check('dropdown triggers and popup windows have a uniform solid outline',
          len(dropdowns) == 12 and all(case['uniformOutline'] for case in dropdowns))
    check('all three glass dropdowns open with the current window material across all four presets',
          {(case['preset'], case['name']) for case in dropdowns} ==
          {(preset, name) for preset in materials for name in ('theme', 'backdrop', 'screen')} and
          all(case['opened'] and case['matching'] and case['independent'] and
              case['openOutsideRoot'] and case['tintedSurface']
              for case in dropdowns))


subprocess.run([str(DOTNET), 'build', str(ROOT / 'tests/Cocoa.WindowProbe/Cocoa.WindowProbe.csproj'),
                '--nologo', '-v', 'minimal'], check=True)
if args.frontend_only:
    report = {'scope': 'frontend'}
    try:
        ui_exit, ui_result, captured, _ = run_frontend_qa(f'CocoaSettingsQa-{uuid4().hex}', frontend_only=True)
        check_frontend(ui_exit, ui_result, captured, frontend_only=True)
        report['frontend'] = ui_result
    except Exception as ex:
        report['error'] = str(ex)
        check('complete settings UI scenario', False)
        print(f'{type(ex).__name__}: {ex}', flush=True)
    report.update(checks=checks, ok=all(case['pass'] for case in checks))
    (OUT / 'frontend-smoke.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
    raise SystemExit(0 if report['ok'] else 1)


EXPECTED_FRAMES = len(json.loads((RUNTIME / 'config/animations.json').read_text(encoding='utf-8'))['frames'])
started = time.time()
profile_arg = '--test-host' if args.isolated else '--portable'
data_folder = RUNTIME / ('test-data' if args.isolated else 'user-data')
if not args.isolated and not data_folder.is_dir() and (APP / 'user-data').is_dir():
    data_folder = APP / 'user-data'
# The test pipe is named after the host PID, so start the child executable directly.
backend = subprocess.Popen([str(RUNTIME / 'Cocoa.Desktop.exe'), profile_arg, '--no-settings'])
original=None;results={}
try:
    for _ in range(100):
        try:original=send(backend.pid);break
        except (OSError,ValueError):time.sleep(.15)
    if original is None:raise RuntimeError('Published host did not start')
    check('desktop executable starts directly', backend.poll() is None)
    check('published host loads all referenced frames', original['Frames'] == EXPECTED_FRAMES)
    results['startup_seconds']=round(time.time()-started,3)
    prefs=original['Settings'].copy();prefs.update(Mode='Quiet',Theme='Dark',Bubbles=False,HideOnFullscreen=True)
    saved=send(backend.pid,'update',Settings=prefs);check('published settings save and bubble off',not saved['Settings']['Bubbles'])
    ui_exit, ui_result, captured, frontend_memory = run_frontend_qa(f'CocoaRabbitHouse-{backend.pid}')
    results['frontend_memory'] = frontend_memory
    check_frontend(ui_exit, ui_result, captured)
    send(backend.pid,'settings');time.sleep(1.3);check('desktop host opens bundled settings frontend',bool(bundled_ui_window()));close_bundled_ui();time.sleep(.4)
    if not args.isolated:
        duplicate=subprocess.Popen([str(LAUNCHER),'--settings']);duplicate.wait(timeout=8);time.sleep(1)
        check('second instance opens existing pets settings',duplicate.returncode==0 and bool(bundled_ui_window()));close_bundled_ui();time.sleep(.4)

    fixture_active, hidden = check_fullscreen(backend.pid)
    time.sleep(1.2);check('real fullscreen fixture automatically hides pet',fixture_active and hidden)
    check('fullscreen exit restores pet',not send(backend.pid)['FullscreenHidden'])
    check('hide command works',send(backend.pid,'hide')['Hidden']);check('home restores hidden pet',not send(backend.pid,'home')['Hidden'])

    prefs=send(backend.pid)['Settings'];prefs.update(Mode='Quiet',Activity=.2,Theme='System',Bubbles=True)
    send(backend.pid,'update',Settings=prefs)
    samples=[metrics(backend.pid)]
    for _ in range(10):time.sleep(3);samples.append(metrics(backend.pid))
    results['runtime_samples']=samples
    elapsed=samples[-1]['at']-samples[0]['at'];results['one_core_cpu_percent']=round(100*(samples[-1]['cpu_seconds']-samples[0]['cpu_seconds'])/elapsed,3)
    check('published host stays responsive after observation', send(backend.pid)['Frames'] == EXPECTED_FRAMES)
    error_log = data_folder / 'errors.log'
    check('no new unhandled errors in published run', not error_log.exists() or error_log.stat().st_mtime < started)
    results['frontend']=ui_result
except Exception as ex:
    results['error']=str(ex);check('complete smoke scenario',False)
    print(type(ex).__name__+': '+str(ex),flush=True)
finally:
    close_bundled_ui()
    if backend.poll() is None:
        try:send(backend.pid,'exit')
        except (OSError,ValueError):pass
        try:backend.wait(timeout=8)
        except subprocess.TimeoutExpired:backend.terminate();backend.wait()
    results.update(checks=checks,backend_exit_code=backend.returncode,ok=all(c['pass'] for c in checks),
                   isolated_profile=args.isolated,elapsed_seconds=round(time.time()-started,3))
    (OUT/'release-smoke.json').write_text(json.dumps(results,ensure_ascii=False,indent=2),encoding='utf-8')
if not results['ok']:raise SystemExit(1)
