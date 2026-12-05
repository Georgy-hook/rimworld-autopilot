from __future__ import annotations

import os
import queue
import shutil
import subprocess
import sys
import threading
import tkinter as tk
import webbrowser
from pathlib import Path
from tkinter import filedialog, messagebox, ttk

from install_payload import copy_install_payload
from app_version import APP_VERSION
from rimworld_installation import (
    SETUP_GUIDE, UnsupportedGameError, apply_mod_setup, discover_game_paths, install_mod, mod_setup_plan,
    prepare_mod_directory, setup_config, setup_target, validate_application_path, validate_setup_locations,
    windows_user_sid,
)
from .services import BASE_DIR, RESOURCE_DIR, load_config
from .theme import COLORS, FONTS, FancyButton, ScrollablePage, ShadowCard, configure_styles, render_photo


PRODUCT_NAME = "RimWorld Autopilot"
DEFAULT_INSTALL_DIR = Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / PRODUCT_NAME


def _default_rimworld(saved_path: str = "") -> Path | None:
    try:
        candidates = discover_game_paths(saved_path, validator=lambda candidate: setup_target(candidate, preinstall=True).game)
    except UnsupportedGameError as exc:
        # Display the recognized installation, not an empty "not found" field.
        # _begin, _install and install_mod all validate the current contents.
        return exc.path
    return candidates[0] if candidates else None


def _source_root() -> Path:
    for candidate in (BASE_DIR, BASE_DIR.parent):
        if (candidate / "requirements.txt").exists() and (candidate / "vendor" / "RIMAPI").exists():
            return candidate
    return BASE_DIR


def _config_dir(application: Path) -> Path:
    if getattr(sys, "frozen", False):
        return Path(os.environ["LOCALAPPDATA"]) / PRODUCT_NAME
    return application


def _argument_path(name: str, fallback: Path | None, *, resolve: bool = True) -> Path | None:
    try:
        index = sys.argv.index(name)
        path = Path(sys.argv[index + 1]).expanduser()
        return path.resolve() if resolve else path.absolute()
    except (ValueError, IndexError, OSError):
        return fallback


def _setup_context(selected, application: Path, user_data_dir: Path | None, original_sid: str | None,
                   same_user_message: str) -> tuple[Path, Path, Path]:
    source = _source_root().resolve()
    application = validate_application_path(application, source, selected.game)
    data = user_data_dir or _config_dir(application)
    if selected.mode == "1.7":
        if application != source:
            raise ValueError("For RimWorld 1.7 configure the current application folder, not a new copy.")
        if getattr(sys, "frozen", False) and (user_data_dir is None or not original_sid
                or original_sid != windows_user_sid() or data.resolve() != _config_dir(application).resolve()):
            raise ValueError(same_user_message)
        if not getattr(sys, "frozen", False) and data.resolve() != application:
            raise ValueError(same_user_message)
    validate_setup_locations(selected, application, data)
    return source, application, data


SETUP_TEXT = {
    "ru": {
        "title": "Установка RimWorld Autopilot", "subtitle": "Настройте локальную Laya и подключите её к своей игре.",
        "install_dir": "Куда установить приложение", "game": "Где установлен RimWorld", "browse": "Выбрать…",
        "game_help": "Windows: RimWorld 1.6 или 1.7.5028 rev893. Для 1.7 помощник сам проверит и при необходимости установит моды.",
        "unsupported": "RimWorld {version}: {layout}",
        "eligible17": "RimWorld 1.7.5028 подходит. Нажмите «Установить Autopilot»: сначала вы увидите, нужны ли изменения.",
        "guide": "Помощь по установке для 1.7", "same_user": "Откройте помощник из панели под тем же пользователем Windows, от которого будете играть. При запросе UAC не меняйте учётную запись.",
        "consent_title": "Установить моды для RimWorld 1.7?",
        "consent": "Закройте RimWorld. Помощник установит RIMAPI 1.12.0.1 и Harmony 3.0.4.0, при необходимости скачав проверенные пакеты.\n\nИгра: {game}\nИзменения:\n{changes}\n\nДля заменяемых файлов будет создана копия в:\n{backup}\n\nПрименить именно эти изменения?",
        "cancelled": "Изменения не подтверждены. Ничего не скачано или установлено.",
        "mods_step": "Проверяю пакеты и резервные копии…", "backup": "Резервная копия: {path}",
        "done17": "Панель настроена. Моды и профиль уже были готовы и не изменились. Игра и автопилот не запущены.",
        "installed17": "Панель настроена. Подтверждённые изменения применены и проверены. Игра и автопилот не запущены.",
        "device": "Как запускать модель", "auto": "Автоматически", "cuda": "Видеокарта NVIDIA", "cpu": "Процессор",
        "device_help": "Авто проверяет CUDA и при несовместимости использует процессор. AMD и ПК без видеокарты работают на CPU. На процессоре решения могут занимать больше времени.",
        "shortcut": "Добавить ярлык на рабочий стол", "install": "Установить Autopilot", "working": "Установка…",
        "ready": "Выберите папки приложения и совместимой игры.",
        "python_missing": "Python 3.10–3.12 не найден. Открыть страницу загрузки Python?",
        "done": "RimWorld Autopilot установлен. Включите Harmony и RIMAPI — RimWorld Autopilot в списке модов, перезапустите игру и откройте приложение с рабочего стола.",
        "invalid": "Выберите папку самой игры, а не Mods или сохранения.", "invalid_install": "Выберите отдельную папку приложения вне RimWorld и исходного пакета.",
        "error": "Не удалось завершить установку", "step_copy": "Размещаю приложение и иллюстрации…",
        "step_python": "Создаю отдельное окружение Python…", "step_packages": "Устанавливаю необходимые пакеты…",
        "step_model": "Загружаю Laya для первого запуска… Это может занять несколько минут.",
        "step_device": "Проверяю совместимость устройства для Laya…",
        "model_failed": "Не удалось загрузить Laya. Проверьте интернет и свободное место, затем повторите установку.",
        "step_mod": "Подключаю игровой мод…", "step_config": "Сохраняю настройки и создаю ярлык…",
        "privacy": "Модель работает локально. Установщик не просит ключ API и не отправляет сохранения в интернет.",
        "art_caption": "Локальный ИИ-пилот\nдля живой колонии",
    },
    "en": {
        "title": "Install RimWorld Autopilot", "subtitle": "Configure local Laya and connect it to your game.",
        "install_dir": "Application folder", "game": "RimWorld folder", "browse": "Browse…",
        "game_help": "Windows: RimWorld 1.6 or 1.7.5028 rev893. For 1.7 the assistant checks the mods and offers to install them if needed.",
        "unsupported": "RimWorld {version}: {layout}",
        "eligible17": "RimWorld 1.7.5028 is supported. Choose Install Autopilot to preview any necessary changes.",
        "guide": "Help with RimWorld 1.7 setup", "same_user": "Open setup from the control center as the Windows user who plays the game. Do not switch accounts at the UAC prompt.",
        "consent_title": "Install the RimWorld 1.7 mods?",
        "consent": "Close RimWorld. Setup will install RIMAPI 1.12.0.1 and Harmony 3.0.4.0, fetching the verified packages if needed.\n\nGame: {game}\nChanges:\n{changes}\n\nExisting items will be backed up under:\n{backup}\n\nApply these changes?",
        "cancelled": "Not confirmed. Nothing was downloaded or installed.",
        "mods_step": "Checking packages and backups…", "backup": "Backup: {path}",
        "done17": "Control center configured. The mods and profile already matched and were not changed. No game or worker was started.",
        "installed17": "Control center configured. Your selected changes were applied and verified. No game or worker was started.",
        "device": "Run the model using", "auto": "Automatic", "cuda": "NVIDIA GPU", "cpu": "CPU",
        "device_help": "Automatic checks CUDA and uses the CPU if it is incompatible. AMD and PCs without a GPU use CPU mode. Decisions may take longer on a CPU.",
        "shortcut": "Add a desktop shortcut", "install": "Install Autopilot", "working": "Installing…",
        "ready": "Choose the application folder and a compatible game folder.",
        "python_missing": "Python 3.10–3.12 was not found. Open the Python download page?",
        "done": "RimWorld Autopilot is installed. Enable Harmony and RIMAPI — RimWorld Autopilot in RimWorld's mod list, restart the game, then open the desktop shortcut.",
        "invalid": "Choose the game directory itself, not saves or Mods.", "invalid_install": "Choose a separate application folder outside RimWorld and the source package.",
        "error": "Setup could not finish", "step_copy": "Installing the application and artwork…",
        "step_python": "Creating an isolated Python environment…", "step_packages": "Installing the required packages…",
        "step_model": "Downloading Laya for first launch… This may take several minutes.",
        "step_device": "Checking the local Laya device…",
        "model_failed": "Could not download Laya. Check your Internet connection and free disk space, then retry setup.",
        "step_mod": "Connecting the game mod…", "step_config": "Saving settings and creating the shortcut…",
        "privacy": "The model runs locally. Setup does not ask for an API key or upload save files.",
        "art_caption": "A local AI autopilot\nfor a living colony",
    },
}


class SetupWindow(tk.Tk):
    def __init__(self) -> None:
        super().__init__()
        if os.environ.get("LAYA_GUI_SMOKE_TEST") == "1":
            self.withdraw()
        self.language = "ru"
        self.events: queue.Queue[tuple[str, str]] = queue.Queue()
        self.title(f"{PRODUCT_NAME} {APP_VERSION} — Setup")
        self.geometry("980x700")
        self.resizable(False, False)
        self.configure(bg=COLORS["window"])
        configure_styles(self)
        application_dir = _argument_path("--installed-dir", BASE_DIR if not getattr(sys, "frozen", False) else DEFAULT_INSTALL_DIR)
        self.user_data_dir = _argument_path("--user-data-dir", None)
        try:
            self.original_sid = sys.argv[sys.argv.index("--original-user-sid") + 1]
        except (IndexError, ValueError):
            self.original_sid = None
        user_config = (self.user_data_dir or _config_dir(application_dir)) / "rimworld-autopilot.json"
        saved_config = load_config(application_dir, config_path=user_config)
        saved_path = saved_config.get("rimworld_path") or ""
        # Leave a forwarded game path intact for the transaction's link checks.
        game = _argument_path("--rimworld-dir", None, resolve=False)
        if game is None:
            game = _default_rimworld(str(saved_path))
        self.install_var = tk.StringVar(value=str(application_dir))
        self.rimworld_var = tk.StringVar(value=str(game) if game else "")
        self.shortcut_var = tk.BooleanVar(value=True)
        has_config = any(path.is_file() for path in (user_config, application_dir / "rimworld-autopilot.json", application_dir / "laya-control.json"))
        saved_device = str(saved_config.get("device") or "auto") if has_config else "auto"
        self.device_code = saved_device if saved_device in {"auto", "cuda", "cpu"} else "auto"
        self.device_var = tk.StringVar(value="")
        self.ui_images: dict[str, tk.PhotoImage] = {}
        self._build()
        self.after(100, self._poll_events)

    def t(self, key: str) -> str:
        return SETUP_TEXT[self.language][key]

    def _build(self) -> None:
        for child in self.winfo_children():
            child.destroy()
        shell = tk.Frame(self, bg=COLORS["window"])
        shell.pack(fill="both", expand=True, padx=22, pady=22)

        art_panel = ShadowCard(shell, padx=0, pady=0, radius=24)
        art_panel.pack(side="left", fill="y", padx=(0, 12))
        art_canvas = tk.Canvas(art_panel.body, width=330, height=628, bg=COLORS["navy"], highlightthickness=0)
        art_canvas.pack()
        self.setup_art = self._load_image("setup-art", "autopilot-setup-kit.png", (300, 274))
        if self.setup_art:
            art_canvas.create_image(165, 285, image=self.setup_art)
        else:
            art_canvas.create_text(165, 270, text="AUTOPILOT", fill=COLORS["cyan"], font=FONTS["title"])
        art_canvas.create_text(30, 34, text="RIMWORLD", fill=COLORS["text"], font=("Segoe UI Black", 18), anchor="nw")
        art_canvas.create_text(30, 66, text="AUTOPILOT", fill=COLORS["cyan"], font=("Segoe UI Semibold", 12), anchor="nw")
        art_canvas.create_text(30, 525, text=self.t("art_caption"), fill=COLORS["text"], font=("Segoe UI Semibold", 18), anchor="nw")
        art_canvas.create_text(30, 592, text="LOCAL  •  PRIVATE  •  OPEN SOURCE", fill=COLORS["violet"], font=("Segoe UI Semibold", 8), anchor="nw")

        right = tk.Frame(shell, bg=COLORS["window"])
        right.pack(side="left", fill="both", expand=True, padx=(12, 0))
        language = tk.Frame(right, bg=COLORS["window"])
        language.pack(fill="x")
        ru_flag = self._load_image("flag-ru", "flag-ru.png", (24, 24))
        en_flag = self._load_image("flag-en", "flag-gb.png", (24, 24))
        FancyButton(language, text="RU", image=ru_flag, width=84, height=36, variant="accent" if self.language == "ru" else "soft", command=lambda: self._set_language("ru")).pack(side="right", padx=(6, 0))
        FancyButton(language, text="EN", image=en_flag, width=84, height=36, variant="accent" if self.language == "en" else "soft", command=lambda: self._set_language("en")).pack(side="right")
        tk.Label(right, text=self.t("title"), bg=COLORS["window"], fg=COLORS["text"], font=FONTS["display"]).pack(anchor="w", pady=(14, 0))
        tk.Label(right, text=self.t("subtitle"), bg=COLORS["window"], fg=COLORS["muted"], font=FONTS["body"]).pack(anchor="w", pady=(4, 14))

        # Keep the primary action reachable on compact/high-DPI Windows desktops.
        self.install_button = FancyButton(right, text=self.t("install"), width=220, height=46, variant="accent", command=self._begin)
        self.install_button.pack(side="bottom", anchor="e", pady=(7, 0))
        self.progress = ttk.Progressbar(right, mode="indeterminate")
        self.progress.pack(side="bottom", fill="x", pady=(4, 0))
        self.status = tk.Label(right, text=self.t("ready"), bg=COLORS["window"], fg=COLORS["muted"],
                               font=FONTS["small"], anchor="w", justify="left", wraplength=500)
        self.status.pack(side="bottom", fill="x")
        form = ScrollablePage(right)
        form.pack(fill="both", expand=True)
        card = ShadowCard(form.body, padx=22, pady=20, radius=22)
        card.pack(fill="both", expand=True)
        self._folder_field(card.body, "install_dir", self.install_var, self._browse_install)
        self._folder_field(card.body, "game", self.rimworld_var, self._browse_game)
        self.game_help = tk.Label(card.body, bg=COLORS["panel"], fg=COLORS["muted"],
                                  font=FONTS["small"], justify="left", wraplength=490)
        self.game_help.pack(anchor="w", pady=(0, 10))
        self._refresh_game_help()
        ttk.Button(card.body, text=self.t("guide"), command=self._open_guide).pack(anchor="w", pady=(0, 4))
        tk.Label(card.body, text=self.t("device"), bg=COLORS["panel"], fg=COLORS["text"], font=FONTS["heading"]).pack(anchor="w")
        device_labels = {"auto": self.t("auto"), "cuda": self.t("cuda"), "cpu": self.t("cpu")}
        self.device_var.set(device_labels.get(self.device_code, self.t("auto")))
        self.device = ttk.Combobox(card.body, state="readonly", textvariable=self.device_var, values=tuple(device_labels.values()), width=31)
        self.device.bind("<<ComboboxSelected>>", lambda _event: setattr(self, "device_code", next((key for key, value in device_labels.items() if value == self.device_var.get()), "auto")))
        self.device.pack(anchor="w", pady=(8, 5))
        tk.Label(card.body, text=self.t("device_help"), bg=COLORS["panel"], fg=COLORS["muted"],
                 font=FONTS["small"], justify="left", wraplength=490).pack(anchor="w", pady=(0, 10))
        ttk.Checkbutton(card.body, text=self.t("shortcut"), variable=self.shortcut_var).pack(anchor="w", pady=(0, 12))
        tk.Label(card.body, text=self.t("privacy"), bg=COLORS["panel"], fg=COLORS["muted"], font=FONTS["small"], justify="left", wraplength=490).pack(anchor="w", pady=(0, 12))

    def _load_image(self, key: str, filename: str, size: tuple[int, int]) -> tk.PhotoImage | None:
        if key in self.ui_images:
            return self.ui_images[key]
        try:
            image = render_photo(RESOURCE_DIR / "assets" / "gui" / filename, size)
            self.ui_images[key] = image
            return image
        except (OSError, tk.TclError):
            return None

    def _folder_field(self, parent: tk.Misc, label: str, variable: tk.StringVar, command) -> None:
        tk.Label(parent, text=self.t(label), bg=COLORS["panel"], fg=COLORS["text"], font=FONTS["heading"]).pack(anchor="w")
        row = tk.Frame(parent, bg=COLORS["panel"])
        row.pack(fill="x", pady=(8, 14))
        entry = tk.Entry(row, textvariable=variable, bg=COLORS["panel_alt"], fg=COLORS["text"], insertbackground=COLORS["cyan"], relief="flat", font=FONTS["body"])
        entry.pack(side="left", fill="x", expand=True, ipady=8)
        if label == "game":
            entry.bind("<FocusOut>", lambda _event: self._refresh_game_help())
        FancyButton(row, text=self.t("browse"), width=104, height=36, variant="soft", command=command).pack(side="right", padx=(8, 0))

    def _set_language(self, language: str) -> None:
        if language != self.language:
            self.language = language
            self._build()

    def _browse_install(self) -> None:
        selected = filedialog.askdirectory(initialdir=self.install_var.get() or str(DEFAULT_INSTALL_DIR.parent))
        if selected:
            self.install_var.set(selected)

    def _browse_game(self) -> None:
        current = Path(self.rimworld_var.get()) if self.rimworld_var.get().strip() else Path.home()
        selected = filedialog.askdirectory(initialdir=str(current if current.is_dir() else Path.home()))
        if selected:
            self.rimworld_var.set(selected)
            self._refresh_game_help()

    def _refresh_game_help(self) -> None:
        text = self.t("game_help")
        try:
            selected = setup_target(self.rimworld_var.get(), preinstall=True) if self.rimworld_var.get().strip() else None
            if selected and selected.mode == "1.7":
                text = self.t("eligible17")
        except UnsupportedGameError as exc:
            text = self.t("unsupported").format(version=exc.version, layout=exc.layout)
        except (ValueError, OSError, RuntimeError):
            pass
        self.game_help.configure(text=text)

    def _open_guide(self) -> None:
        guide = BASE_DIR / SETUP_GUIDE
        try:
            if not guide.is_file():
                raise FileNotFoundError(guide)
            subprocess.Popen([str(Path(os.environ["SystemRoot"]) / "System32/notepad.exe"), str(guide)])
        except OSError as exc:
            messagebox.showerror(self.t("title"), str(exc))

    def _begin(self) -> None:
        try:
            if not self.rimworld_var.get().strip():
                raise ValueError("Choose a game folder.")
            selected = setup_target(self.rimworld_var.get(), preinstall=True)
        except UnsupportedGameError as exc:
            messagebox.showerror(self.t("title"), self.t("unsupported").format(version=exc.version, layout=exc.layout))
            return
        except (ValueError, OSError, RuntimeError):
            messagebox.showerror(self.t("title"), self.t("invalid"))
            return
        try:
            if not self.install_var.get().strip():
                raise ValueError(self.t("invalid_install"))
            destination = Path(os.path.expandvars(self.install_var.get())).expanduser()
            _, install_dir, user_data = _setup_context(
                selected, destination, self.user_data_dir, self.original_sid, self.t("same_user")
            )
            plan = mod_setup_plan(selected)
        except (ValueError, OSError, RuntimeError, ImportError) as exc:
            messagebox.showerror(self.t("title"), str(exc))
            return
        confirmed_token = None
        if not plan["ready"]:
            changes = "\n".join(f"• {item}" for item in plan["changes"])
            prompt = self.t("consent").format(game=selected.game, changes=changes, backup=user_data / "mod-backups")
            if not messagebox.askyesno(self.t("consent_title"), prompt, default=messagebox.NO, parent=self):
                self.status.configure(text=self.t("cancelled"))
                return
            confirmed_token = plan["token"]
        python = self._find_python(install_dir / ".venv" / "Scripts" / "python.exe")
        if not python:
            if messagebox.askyesno(self.t("title"), self.t("python_missing")):
                webbrowser.open("https://www.python.org/downloads/windows/")
            return
        self.install_button.configure(state="disabled", text=self.t("working"))
        self.progress.start(12)
        arguments = (python, selected.game, install_dir, self.device_code, self.shortcut_var.get(), self.user_data_dir,
                     confirmed_token, selected.mode)
        threading.Thread(target=self._install, args=arguments, daemon=True).start()

    @staticmethod
    def _find_python(existing_env: Path | None = None) -> Path | None:
        candidates = [existing_env] if existing_env and existing_env.is_file() else []
        if not getattr(sys, "frozen", False):
            candidates.append(Path(sys.executable))
        for name in ("py", "python"):
            executable = shutil.which(name)
            if not executable:
                continue
            versions = ("-3.12", "-3.11", "-3.10") if name == "py" else (None,)
            for version in versions:
                command = [executable, *([version] if version else []), "-c", "import sys;print(sys.executable)"]
                try:
                    candidates.append(Path(subprocess.check_output(command, text=True, creationflags=subprocess.CREATE_NO_WINDOW).strip()))
                except (OSError, subprocess.SubprocessError):
                    pass
        for candidate in candidates:
            try:
                version = subprocess.check_output([str(candidate), "-c", "import sys;print(f'{sys.version_info.major}.{sys.version_info.minor}')"], text=True, creationflags=subprocess.CREATE_NO_WINDOW).strip()
                major, minor = map(int, version.split("."))
                if major == 3 and 10 <= minor <= 12:
                    return candidate
            except (OSError, ValueError, subprocess.SubprocessError):
                continue
        return None

    def _emit(self, kind: str, value: str) -> None:
        self.events.put((kind, value))

    @staticmethod
    def _run(args: list[str], cwd: Path) -> None:
        subprocess.run(args, cwd=cwd, check=True, creationflags=subprocess.CREATE_NO_WINDOW)

    @staticmethod
    def _copy_payload(source: Path, destination: Path) -> None:
        copy_install_payload(source, destination)

    @staticmethod
    def _create_shortcut(install_dir: Path, venv_python: Path) -> None:
        executable = install_dir / "RimWorld-Autopilot.exe"
        arguments = ""
        if not executable.exists():
            executable = venv_python.with_name("pythonw.exe")
            arguments = f'"{install_dir / "autopilot_control.py"}"'
        desktop = Path(os.environ.get("USERPROFILE", str(Path.home()))) / "Desktop"
        shortcut = desktop / "RimWorld Autopilot.lnk"
        env = os.environ.copy()
        env.update({"RWA_LINK": str(shortcut), "RWA_TARGET": str(executable), "RWA_ARGS": arguments, "RWA_WORK": str(install_dir), "RWA_ICON": str(install_dir / "RimWorld-Autopilot.exe")})
        script = "$w=New-Object -ComObject WScript.Shell;$s=$w.CreateShortcut($env:RWA_LINK);$s.TargetPath=$env:RWA_TARGET;$s.Arguments=$env:RWA_ARGS;$s.WorkingDirectory=$env:RWA_WORK;if(Test-Path -LiteralPath $env:RWA_ICON){$s.IconLocation=$env:RWA_ICON};$s.Save()"
        subprocess.run(["powershell", "-NoProfile", "-WindowStyle", "Hidden", "-Command", script], check=True, env=env, creationflags=subprocess.CREATE_NO_WINDOW)

    def _install(self, python: Path, rimworld: Path, install_dir: Path, device: str, shortcut: bool,
                 user_data_dir: Path | None = None, confirmed_token: str | None = None, expected_mode: str | None = None) -> None:
        backup_note = ""
        changed = False
        try:
            selected = setup_target(rimworld, preinstall=True)
            rimworld = selected.game
            if expected_mode is not None and selected.mode != expected_mode:
                raise ValueError("The selected game changed after preview. Run setup again.")
            source_root, install_dir, user_data = _setup_context(selected, install_dir, user_data_dir,
                                                                 getattr(self, "original_sid", None), self.t("same_user"))
            if confirmed_token is not None:
                self._emit("status", self.t("mods_step"))
                result = apply_mod_setup(selected, confirmed_token, install_dir, user_data,
                                         progress=lambda text: self._emit("status", text))
                changed = bool(result["changed"])
                if result["backup"]:
                    backup_note = "\n\n" + self.t("backup").format(path=result["backup"])
            if selected.mode == "1.7":
                if setup_target(rimworld) != selected:
                    raise ValueError("Game/profile did not pass its readiness check. Run setup again.")
            else:
                prepare_mod_directory(rimworld)
            self._emit("status", self.t("step_copy"))
            if source_root != install_dir:
                self._copy_payload(source_root, install_dir)
            venv = install_dir / ".venv"
            venv_python = venv / "Scripts" / "python.exe"
            self._emit("status", self.t("step_python"))
            if not venv_python.exists():
                self._run([str(python), "-m", "venv", str(venv)], install_dir)
            self._emit("status", self.t("step_packages"))
            self._run([str(venv_python), "-m", "pip", "install", "--upgrade", "pip"], install_dir)
            if device == "cpu":
                self._run([str(venv_python), "-m", "pip", "install", "torch", "--index-url", "https://download.pytorch.org/whl/cpu"], install_dir)
            self._run([str(venv_python), "-m", "pip", "install", "-r", str(install_dir / "requirements.txt")], install_dir)
            self._emit("status", self.t("step_device"))
            self._run([str(venv_python), str(install_dir / "laya_runtime.py"), "--device", device,
                       "--output", str(install_dir / "model-device.json")], install_dir)
            self._emit("status", self.t("step_model"))
            try:
                self._run([str(venv_python), str(install_dir / "rimworld_laya.py"), "download-model"], install_dir)
            except subprocess.CalledProcessError as exc:
                raise RuntimeError(self.t("model_failed")) from exc
            if setup_target(rimworld) != selected:
                raise ValueError("The selected game changed during setup. Run setup again.")
            if selected.mode == "1.6":
                self._emit("status", self.t("step_mod"))
                source = (install_dir / "vendor" / "RIMAPI").resolve()
                install_mod(source, rimworld, install_dir / "mod-backups")
            self._emit("status", self.t("step_config"))
            setup_config(install_dir, user_data / "rimworld-autopilot.json", selected, device)
            if shortcut:
                self._create_shortcut(install_dir, venv_python)
            message = self.t("done") if selected.mode == "1.6" else self.t("installed17" if changed else "done17")
            self._emit("done", message + backup_note)
        except Exception as exc:
            self._emit("error", f"{self.t('error')}: {exc}{backup_note}")

    def _poll_events(self) -> None:
        try:
            while True:
                kind, value = self.events.get_nowait()
                # Full details and backup path remain in the result dialog, not a multi-screen status label.
                self.status.configure(text=value.splitlines()[0][:150] if value else "",
                                      fg=COLORS["red"] if kind == "error" else COLORS["green"] if kind == "done" else COLORS["muted"])
                if kind in {"done", "error"}:
                    self.progress.stop()
                    self.install_button.configure(state="normal", text=self.t("install"))
                    (messagebox.showinfo if kind == "done" else messagebox.showerror)(self.t("title"), value)
        except queue.Empty:
            pass
        self.after(100, self._poll_events)


def run() -> None:
    SetupWindow().mainloop()
