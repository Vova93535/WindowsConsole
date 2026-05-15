using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Runtime.InteropServices;

namespace WindowsConsole
{
    // ==================== ИНТЕРФЕЙС ФАЙЛОВОЙ СИСТЕМЫ ====================
    public interface IFileSystem
    {
        string CurrentDirectory { get; set; }
        bool DirectoryExists(string path);
        bool FileExists(string path);
        void CreateDirectory(string path);
        string[] GetDirectories(string path);
        string[] GetFiles(string path);
        void CopyFile(string source, string dest, bool overwrite = true);
        void DeleteFile(string path);
        void DeleteDirectory(string path, bool recursive);
        void Move(string source, string dest);
        FileInfo GetFileInfo(string path);
        DirectoryInfo GetDirectoryInfo(string path);
        string GetFullPath(string path);
        string Combine(string path1, string path2);
        void SetFileAttributes(string path, FileAttributes attributes);
        FileAttributes GetFileAttributes(string path);
    }

    // ==================== РЕАЛЬНАЯ ФАЙЛОВАЯ СИСТЕМА ====================
    public class RealFileSystem : IFileSystem
    {
        private string _currentDirectory = Directory.GetCurrentDirectory();

        public string CurrentDirectory
        {
            get
            {
                // Путь к временной папке текущего пользователя
                string tempPath = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                // Если текущий путь лежит внутри Temp (без учёта регистра)
                if (_currentDirectory.StartsWith(tempPath, StringComparison.OrdinalIgnoreCase))
                {
                    // Вырезаем Temp-префикс
                    string relativePart = _currentDirectory.Substring(tempPath.Length)
                                                           .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                    // Корень диска (например, "C:\")
                    string root = Path.GetPathRoot(_currentDirectory) ?? string.Empty;

                    // Возвращаем сокращённое представление
                    return Path.Combine(root, relativePart);
                }

                // Для всех остальных путей возвращаем как есть
                return _currentDirectory;
            }
            set
            {
                if (Directory.Exists(value))
                    _currentDirectory = Path.GetFullPath(value);
                else
                    throw new DirectoryNotFoundException();
            }
        }

        private string GetAbsolutePath(string path)
        {
            if (Path.IsPathRooted(path))
                return path;
            return Path.Combine(_currentDirectory, path);
        }

        // Все остальные методы остаются без изменений
        public bool DirectoryExists(string path) => Directory.Exists(GetAbsolutePath(path));
        public bool FileExists(string path) => File.Exists(GetAbsolutePath(path));
        public void CreateDirectory(string path) => Directory.CreateDirectory(GetAbsolutePath(path));
        public string[] GetDirectories(string path) => Directory.GetDirectories(GetAbsolutePath(path));
        public string[] GetFiles(string path) => Directory.GetFiles(GetAbsolutePath(path));
        public void CopyFile(string source, string dest, bool overwrite = true) => File.Copy(GetAbsolutePath(source), GetAbsolutePath(dest), overwrite);
        public void DeleteFile(string path) => File.Delete(GetAbsolutePath(path));
        public void DeleteDirectory(string path, bool recursive) => Directory.Delete(GetAbsolutePath(path), recursive);
        public void Move(string source, string dest)
        {
            string srcAbs = GetAbsolutePath(source);
            string dstAbs = GetAbsolutePath(dest);
            if (FileExists(srcAbs))
                File.Move(srcAbs, dstAbs);
            else if (DirectoryExists(srcAbs))
                Directory.Move(srcAbs, dstAbs);
        }
        public FileInfo GetFileInfo(string path) => new FileInfo(GetAbsolutePath(path));
        public DirectoryInfo GetDirectoryInfo(string path) => new DirectoryInfo(GetAbsolutePath(path));
        public string GetFullPath(string path) => Path.GetFullPath(GetAbsolutePath(path));
        public string Combine(string path1, string path2) => Path.Combine(path1, path2);
        public void SetFileAttributes(string path, FileAttributes attributes) => File.SetAttributes(GetAbsolutePath(path), attributes);
        public FileAttributes GetFileAttributes(string path) => File.GetAttributes(GetAbsolutePath(path));
    }

    // ==================== ВИРТУАЛЬНЫЙ ДИСК .VMWC ====================
    public class VmwcVirtualDisk : IDisposable
    {
        private readonly string _vmwcFilePath;
        private string _mountPoint;
        private bool _isMounted;
        private readonly Dictionary<string, string> _metadata;

        public string MountPoint => _mountPoint;
        public bool IsMounted => _isMounted;
        public string VolumeLabel { get; private set; }
        public string VirtualRoot => VolumeLabel + ":\\";

        private VmwcVirtualDisk(string vmwcPath, string mountPoint, Dictionary<string, string> metadata)
        {
            _vmwcFilePath = vmwcPath;
            _mountPoint = mountPoint;
            _metadata = metadata ?? new Dictionary<string, string>();
        }

        public static VmwcVirtualDisk Create(string vmwcPath, long sizeMB = 100)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
            Directory.CreateDirectory(tempDir);

            // Записываем метаданные в текстовый файл
            string metaPath = Path.Combine(tempDir, "vmwc_meta.txt");
            using (var writer = new StreamWriter(metaPath, false, Encoding.UTF8))
            {
                writer.WriteLine("magic=VMWC");
                writer.WriteLine("version=1");
                writer.WriteLine($"created={DateTime.UtcNow:O}");
                writer.WriteLine($"size_limit_mb={sizeMB}");
            }

            // Создаём ZIP-архив
            ZipFile.CreateFromDirectory(tempDir, vmwcPath);
            Directory.Delete(tempDir, true);

            var metadata = new Dictionary<string, string>
            {
                ["magic"] = "VMWC",
                ["version"] = "1",
                ["size_limit_mb"] = sizeMB.ToString()
            };

            // Генерируем метку тома из имени файла (без расширения) или GUID
            string label = Path.GetFileNameWithoutExtension(vmwcPath);
            if (string.IsNullOrWhiteSpace(label) || label.Length > 8)
                label = "VMWC_" + Guid.NewGuid().ToString("N").Substring(0, 4).ToUpper();
            else
                label = label.ToUpperInvariant().Replace(" ", "_");

            var disk = new VmwcVirtualDisk(vmwcPath, null, metadata);
            disk.VolumeLabel = label;
            return disk;
        }

        public static VmwcVirtualDisk Open(string vmwcPath)
        {
            if (!File.Exists(vmwcPath))
                throw new FileNotFoundException("Файл виртуального диска не найден.");

            string tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
            ZipFile.ExtractToDirectory(vmwcPath, tempDir);

            string metaPath = Path.Combine(tempDir, "vmwc_meta.txt");
            var metadata = new Dictionary<string, string>();
            if (File.Exists(metaPath))
            {
                foreach (string line in File.ReadAllLines(metaPath))
                {
                    string[] parts = line.Split('=');
                    if (parts.Length == 2)
                        metadata[parts[0]] = parts[1];
                }
            }
            Directory.Delete(tempDir, true);

            var disk = new VmwcVirtualDisk(vmwcPath, null, metadata);
            // Метку можно сохранять в метаданных, но пока генерируем из имени файла
            string label = Path.GetFileNameWithoutExtension(vmwcPath);
            if (string.IsNullOrWhiteSpace(label))
                label = "VMWC_" + Guid.NewGuid().ToString("N").Substring(0, 4).ToUpper();
            disk.VolumeLabel = label.ToUpperInvariant().Replace(" ", "_");
            return disk;
        }

        public void Mount()
        {
            if (_isMounted)
                throw new InvalidOperationException("Диск уже смонтирован.");

            _mountPoint = Path.Combine(Path.GetTempPath(), "Vmwc_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_mountPoint);
            ZipFile.ExtractToDirectory(_vmwcFilePath, _mountPoint);
            _isMounted = true;
        }

        public void Unmount()
        {
            if (!_isMounted)
                return;

            if (File.Exists(_vmwcFilePath))
                File.Delete(_vmwcFilePath);
            ZipFile.CreateFromDirectory(_mountPoint, _vmwcFilePath);
            Directory.Delete(_mountPoint, true);
            _isMounted = false;
        }

        public void Dispose()
        {
            if (_isMounted)
                Unmount();
        }
    }

    // ==================== ВИРТУАЛЬНАЯ ФАЙЛОВАЯ СИСТЕМА ====================
    public class VmwcFileSystem : IFileSystem
    {
        private readonly VmwcVirtualDisk _disk;
        private string _physicalCurrentDirectory;   // реальный путь внутри MountPoint
        private readonly string _physicalMountPoint;
        private readonly string _virtualRoot;

        public VmwcFileSystem(VmwcVirtualDisk disk)
        {
            _disk = disk ?? throw new ArgumentNullException(nameof(disk));
            if (!_disk.IsMounted)
                _disk.Mount();

            _physicalMountPoint = _disk.MountPoint.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            _virtualRoot = _disk.VirtualRoot;
            _physicalCurrentDirectory = _physicalMountPoint;
        }

        // *** ДОБАВЛЕНО: Публичное свойство для доступа к физическому текущему каталогу ***
        public string PhysicalCurrentDirectory => _physicalCurrentDirectory;

        // Преобразует виртуальный или физический путь в абсолютный физический
        private string ResolveToPhysicalPath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return _physicalCurrentDirectory;

            // Если путь уже является физическим и корневым (начинается с буквы диска или \\)
            if (Path.IsPathRooted(path))
            {
                // Проверяем, не указывает ли он на виртуальный корень?
                if (path.StartsWith(_virtualRoot, StringComparison.OrdinalIgnoreCase))
                {
                    string relative = path.Substring(_virtualRoot.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    return Path.Combine(_physicalMountPoint, relative);
                }

                // Иначе это абсолютный физический путь.
                return Path.GetFullPath(path);
            }

            // Относительный путь – комбинируем с текущим физическим
            return Path.GetFullPath(Path.Combine(_physicalCurrentDirectory, path));
        }

        // Преобразует физический путь обратно в виртуальный (для отображения)
        private string PhysicalToVirtualPath(string physicalPath)
        {
            physicalPath = Path.GetFullPath(physicalPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (physicalPath.StartsWith(_physicalMountPoint, StringComparison.OrdinalIgnoreCase))
            {
                if (physicalPath.Length == _physicalMountPoint.Length)
                    return _virtualRoot; // корень диска

                string relative = physicalPath.Substring(_physicalMountPoint.Length)
                                             .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return Path.Combine(_virtualRoot, relative);
            }

            // Если физический путь выходит за пределы MountPoint, возвращаем его как есть (или можно запретить)
            return physicalPath;
        }

        public string CurrentDirectory
        {
            get => PhysicalToVirtualPath(_physicalCurrentDirectory);
            set
            {
                string physical = ResolveToPhysicalPath(value);
                if (!Directory.Exists(physical))
                    throw new DirectoryNotFoundException($"Путь не существует: {value}");

                _physicalCurrentDirectory = physical;
            }
        }

        // Все методы IFileSystem используют физический путь
        public bool DirectoryExists(string path) => Directory.Exists(ResolveToPhysicalPath(path));
        public bool FileExists(string path) => File.Exists(ResolveToPhysicalPath(path));
        public void CreateDirectory(string path) => Directory.CreateDirectory(ResolveToPhysicalPath(path));
        public string[] GetDirectories(string path) => Directory.GetDirectories(ResolveToPhysicalPath(path));
        public string[] GetFiles(string path) => Directory.GetFiles(ResolveToPhysicalPath(path));
        public void CopyFile(string source, string dest, bool overwrite = true)
            => File.Copy(ResolveToPhysicalPath(source), ResolveToPhysicalPath(dest), overwrite);
        public void DeleteFile(string path) => File.Delete(ResolveToPhysicalPath(path));
        public void DeleteDirectory(string path, bool recursive)
            => Directory.Delete(ResolveToPhysicalPath(path), recursive);
        public void Move(string source, string dest)
        {
            string src = ResolveToPhysicalPath(source);
            string dst = ResolveToPhysicalPath(dest);
            if (File.Exists(src))
                File.Move(src, dst);
            else if (Directory.Exists(src))
                Directory.Move(src, dst);
            else
                throw new FileNotFoundException("Источник не найден.");
        }
        public FileInfo GetFileInfo(string path) => new FileInfo(ResolveToPhysicalPath(path));
        public DirectoryInfo GetDirectoryInfo(string path) => new DirectoryInfo(ResolveToPhysicalPath(path));
        public string GetFullPath(string path) => PhysicalToVirtualPath(ResolveToPhysicalPath(path));
        public string Combine(string path1, string path2) => Path.Combine(path1, path2);
        public void SetFileAttributes(string path, FileAttributes attributes)
            => File.SetAttributes(ResolveToPhysicalPath(path), attributes);
        public FileAttributes GetFileAttributes(string path) => File.GetAttributes(ResolveToPhysicalPath(path));
    }

    // ==================== ОСНОВНАЯ ПРОГРАММА ====================
    internal class Program
    {
        // ==================== P/Invoke для смены шрифта консоли ====================
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetCurrentConsoleFontEx(IntPtr consoleOutput, bool maximumWindow, ref CONSOLE_FONT_INFO_EX consoleCurrentFontEx);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct CONSOLE_FONT_INFO_EX
        {
            public uint cbSize;
            public uint nFont;
            public short dwFontSizeX;
            public short dwFontSizeY;
            public uint FontFamily;
            public uint FontWeight;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string FaceName;
        }

        // ==================== ЗАПУСК КОММАНД CMD ====================
        private static void ExecuteExternalCommand(string command)
        {
            try
            {
                // Получаем реальный физический путь для рабочего каталога
                string workingDir = GetPhysicalWorkingDirectory();

                var process = new System.Diagnostics.Process
                {
                    StartInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c " + command,
                        WorkingDirectory = workingDir,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };

                process.Start();
                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();

                Console.Write(output);
                if (!string.IsNullOrEmpty(error))
                    Console.Write(error);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Ошибка выполнения команды: {ex.Message}");
            }
        }

        private static string GetPhysicalWorkingDirectory()
        {
            if (_fileSystem is RealFileSystem realFs)
            {
                return realFs.CurrentDirectory;
            }
            else if (_fileSystem is VmwcFileSystem vmwcFs)
            {
                return vmwcFs.PhysicalCurrentDirectory;
            }
            // Fallback – текущий каталог процесса
            return Directory.GetCurrentDirectory();
        }

        // ==================== ПОЛНАЯ ЛОКАЛИЗАЦИЯ ====================
        private static readonly Dictionary<string, Dictionary<string, string>> Locales =
            new Dictionary<string, Dictionary<string, string>>
            {
                // (содержимое словарей ru, en, zh остаётся без изменений, как в предыдущей версии)
                // Для краткости здесь не дублируется, но в реальном файле оно должно быть полностью!
                // Убедитесь, что вы скопировали все три словаря из вашего исходного кода.
                ["ru"] = new Dictionary<string, string>
                {
                    ["Title"] = "DeepSeek_Expert Windows Console 1.00 [Русский]",
                    ["HeaderLine1"] = "|   DeepSeek_Expert   |",
                    ["HeaderLine2"] = "|   Windows Console   |",
                    ["HeaderLine3"] = "|   Версия 1.00       |",
                    ["HeaderLine4"] = "|   (c) 2025 DeepSeek |",
                    ["Prompt"] = "{0}>",
                    ["UnknownCommand"] = "Команда не распознана. Введите 'help' для списка команд.",
                    ["Help"] = "Доступные команды:",
                    ["Version"] = "DeepSeek_Expert Windows Console 1.00 (Сборка 1000)",
                    ["ExitMessage"] = "Завершение работы...",
                    ["Loading"] = "Загрузка системы",
                    ["Done"] = "Готово",
                    ["DirHeader"] = " Содержимое папки {0}",
                    ["DirFile"] = "{0,10} {1}",
                    ["DirDir"] = "<DIR>      {0}",
                    ["DirNoFiles"] = "Файлы не найдены.",
                    ["CdSuccess"] = "Текущий каталог: {0}",
                    ["CdError"] = "Системе не удается найти указанный путь.",
                    ["CopySuccess"] = "Скопировано: {0} -> {1}",
                    ["CopyError"] = "Ошибка копирования: {0}",
                    ["DelSuccess"] = "Удалён файл: {0}",
                    ["DelError"] = "Ошибка удаления: {0}",
                    ["EchoState"] = "ECHO {0}.",
                    ["EchoOn"] = "вкл",
                    ["EchoOff"] = "выкл",
                    ["Date"] = "Текущая дата: {0:dd.MM.yyyy}",
                    ["Time"] = "Текущее время: {0:HH:mm:ss}",
                    ["PressAnyKey"] = "Нажмите любую клавишу для продолжения...",
                    ["LangSet"] = "Язык установлен: {0}",
                    ["LangUnknown"] = "Неизвестный язык. Доступны: ru, en, zh.",
                    ["AttrHeader"] = " Атрибуты файла {0}",
                    ["AttrSet"] = "Атрибут {0} установлен для {1}.",
                    ["AttrClear"] = "Атрибут {0} снят для {1}.",
                    ["AttrInvalid"] = "Неверный атрибут. Используйте +R, -R, +H, -H, +S, -S.",
                    ["TypeError"] = "Ошибка чтения файла: {0}",
                    ["MkDirSuccess"] = "Каталог создан: {0}",
                    ["MkDirError"] = "Не удалось создать каталог: {0}",
                    ["RmDirSuccess"] = "Каталог удалён: {0}",
                    ["RmDirError"] = "Не удалось удалить каталог: {0}",
                    ["RenSuccess"] = "Файл переименован: {0} -> {1}",
                    ["RenError"] = "Ошибка переименования: {0}",
                    ["MoveSuccess"] = "Перемещено: {0} -> {1}",
                    ["MoveError"] = "Ошибка перемещения: {0}",
                    ["TitleSet"] = "Заголовок окна изменён на: {0}",
                    ["ColorInvalid"] = "Неверный код цвета. Используйте два шестнадцатеричных символа (0-F).",
                    ["TreeHeader"] = "Структура папок для {0}",
                    ["RegHelp"] = "REG [QUERY|ADD|DELETE] [параметры]",
                    ["RegError"] = "Ошибка. Неверный синтаксис.\nВведите 'REG /?' для получения справки.",
                },
                ["en"] = new Dictionary<string, string>
                {
                    ["Title"] = "DeepSeek_Expert Windows Console 1.00 [English]",
                    ["HeaderLine1"] = "|   DeepSeek_Expert   |",
                    ["HeaderLine2"] = "|   Windows Console   |",
                    ["HeaderLine3"] = "|   Version 1.00      |",
                    ["HeaderLine4"] = "|   (c) 2025 DeepSeek |",
                    ["Prompt"] = "{0}>",
                    ["UnknownCommand"] = "Command not recognized. Type 'help' for available commands.",
                    ["Help"] = "Available commands:",
                    ["Version"] = "DeepSeek_Expert Windows Console 1.00 (Build 1000)",
                    ["ExitMessage"] = "Exiting...",
                    ["Loading"] = "Loading system",
                    ["Done"] = "Done",
                    ["DirHeader"] = " Directory of {0}",
                    ["DirFile"] = "{0,10} {1}",
                    ["DirDir"] = "<DIR>      {0}",
                    ["DirNoFiles"] = "File Not Found.",
                    ["CdSuccess"] = "Current directory: {0}",
                    ["CdError"] = "The system cannot find the path specified.",
                    ["CopySuccess"] = "Copied: {0} -> {1}",
                    ["CopyError"] = "Copy error: {0}",
                    ["DelSuccess"] = "Deleted file: {0}",
                    ["DelError"] = "Delete error: {0}",
                    ["EchoState"] = "ECHO is {0}.",
                    ["EchoOn"] = "on",
                    ["EchoOff"] = "off",
                    ["Date"] = "Current date: {0:MM/dd/yyyy}",
                    ["Time"] = "Current time: {0:HH:mm:ss}",
                    ["PressAnyKey"] = "Press any key to continue...",
                    ["LangSet"] = "Language set: {0}",
                    ["LangUnknown"] = "Unknown language. Available: ru, en, zh.",
                    ["AttrHeader"] = " Attributes of {0}",
                    ["AttrSet"] = "Attribute {0} set for {1}.",
                    ["AttrClear"] = "Attribute {0} cleared for {1}.",
                    ["AttrInvalid"] = "Invalid attribute. Use +R, -R, +H, -H, +S, -S.",
                    ["TypeError"] = "Error reading file: {0}",
                    ["MkDirSuccess"] = "Directory created: {0}",
                    ["MkDirError"] = "Failed to create directory: {0}",
                    ["RmDirSuccess"] = "Directory removed: {0}",
                    ["RmDirError"] = "Failed to remove directory: {0}",
                    ["RenSuccess"] = "File renamed: {0} -> {1}",
                    ["RenError"] = "Rename error: {0}",
                    ["MoveSuccess"] = "Moved: {0} -> {1}",
                    ["MoveError"] = "Move error: {0}",
                    ["TitleSet"] = "Window title changed to: {0}",
                    ["ColorInvalid"] = "Invalid color code. Use two hex digits (0-F).",
                    ["TreeHeader"] = "Folder structure for {0}",
                    ["RegHelp"] = "REG [QUERY|ADD|DELETE] [parameters]",
                    ["RegError"] = "Error. Invalid syntax.\nType 'REG /?' for usage.",
                },
                ["zh"] = new Dictionary<string, string>
                {
                    ["Title"] = "DeepSeek_Expert Windows Console 1.00 [中文]",
                    ["HeaderLine1"] = "|   DeepSeek_Expert   |",
                    ["HeaderLine2"] = "|   Windows 控制台    |",
                    ["HeaderLine3"] = "|   版本 1.00         |",
                    ["HeaderLine4"] = "|   (c) 2025 DeepSeek |",
                    ["Prompt"] = "{0}>",
                    ["UnknownCommand"] = "命令无法识别。输入 'help' 查看可用命令。",
                    ["Help"] = "可用命令:",
                    ["Version"] = "DeepSeek_Expert Windows Console 1.00 (内部版本 1000)",
                    ["ExitMessage"] = "正在退出...",
                    ["Loading"] = "正在加载系统",
                    ["Done"] = "完成",
                    ["DirHeader"] = " {0} 的目录",
                    ["DirFile"] = "{0,10} {1}",
                    ["DirDir"] = "<DIR>      {0}",
                    ["DirNoFiles"] = "找不到文件。",
                    ["CdSuccess"] = "当前目录: {0}",
                    ["CdError"] = "系统找不到指定的路径。",
                    ["CopySuccess"] = "已复制: {0} -> {1}",
                    ["CopyError"] = "复制错误: {0}",
                    ["DelSuccess"] = "已删除文件: {0}",
                    ["DelError"] = "删除错误: {0}",
                    ["EchoState"] = "ECHO 处于 {0} 状态。",
                    ["EchoOn"] = "开启",
                    ["EchoOff"] = "关闭",
                    ["Date"] = "当前日期: {0:yyyy年MM月dd日}",
                    ["Time"] = "当前时间: {0:HH:mm:ss}",
                    ["PressAnyKey"] = "按任意键继续...",
                    ["LangSet"] = "语言设置为: {0}",
                    ["LangUnknown"] = "未知语言。可用: ru, en, zh。",
                    ["AttrHeader"] = " {0} 的属性",
                    ["AttrSet"] = "已为 {1} 设置属性 {0}。",
                    ["AttrClear"] = "已为 {1} 清除属性 {0}。",
                    ["AttrInvalid"] = "无效的属性。请使用 +R, -R, +H, -H, +S, -S。",
                    ["TypeError"] = "读取文件错误: {0}",
                    ["MkDirSuccess"] = "目录已创建: {0}",
                    ["MkDirError"] = "无法创建目录: {0}",
                    ["RmDirSuccess"] = "目录已删除: {0}",
                    ["RmDirError"] = "无法删除目录: {0}",
                    ["RenSuccess"] = "文件已重命名: {0} -> {1}",
                    ["RenError"] = "重命名错误: {0}",
                    ["MoveSuccess"] = "已移动: {0} -> {1}",
                    ["MoveError"] = "移动错误: {0}",
                    ["TitleSet"] = "窗口标题已更改为: {0}",
                    ["ColorInvalid"] = "无效的颜色代码。请使用两位十六进制数字 (0-F)。",
                    ["TreeHeader"] = "文件夹结构: {0}",
                    ["RegHelp"] = "REG [QUERY|ADD|DELETE] [参数]",
                    ["RegError"] = "错误。无效的语法。\n输入 'REG /?' 查看用法。",
                }
            };

        private static Dictionary<string, string> _currentLocale;
        private static IFileSystem _fileSystem;
        private static VmwcVirtualDisk _virtualDisk;
        private static bool _echoEnabled = true;
        private static ConsoleColor _defaultForeground = ConsoleColor.Gray;
        private static ConsoleColor _defaultBackground = ConsoleColor.Black;

        static void Main(string[] args)
        {
            // Принудительно переключаем кодовую страницу консоли на UTF-8
            try
            {
                var process = new System.Diagnostics.Process
                {
                    StartInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "chcp",
                        Arguments = "65001",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true
                    }
                };
                process.Start();
                process.WaitForExit();
            }
            catch { /* если chcp недоступен — игнорируем */ }


            // Настройка кодировок и шрифта для корректного отображения всех языков
            Console.OutputEncoding = Encoding.UTF8;
            Console.InputEncoding = Encoding.UTF8;

            // Пытаемся установить TrueType-шрифт, поддерживающий Unicode (важно для Win7 и китайского)
            try
            {
                IntPtr hnd = GetStdHandle(-11); // STD_OUTPUT_HANDLE
                if (hnd != IntPtr.Zero)
                {
                    CONSOLE_FONT_INFO_EX info = new CONSOLE_FONT_INFO_EX();
                    info.cbSize = (uint)Marshal.SizeOf(info);
                    // Используем Microsoft YaHei для китайского или Consolas как fallback
                    info.FaceName = "Arial";
                    if (!SetCurrentConsoleFontEx(hnd, false, ref info))
                    {
                        // Пробуем Consolas
                        info.FaceName = "Consolas";
                        SetCurrentConsoleFontEx(hnd, false, ref info);
                    }
                }
            }
            catch
            {
                // Игнорируем ошибки смены шрифта
            }

            string lang = DetectLanguage(args);
            _currentLocale = Locales.ContainsKey(lang) ? Locales[lang] : Locales["en"];
            Console.Title = _currentLocale["Title"];
            Console.BackgroundColor = _defaultBackground;
            Console.ForegroundColor = _defaultForeground;
            Console.Clear();

            ShowSplashScreen();

            if (!SetupWizard())
            {
                Console.WriteLine("Настройка прервана. Программа завершена.");
                return;
            }

            Console.Clear();
            DrawHeader();
            RunCommandLoop();

            _virtualDisk?.Dispose();
        }

        private static string DetectLanguage(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
                if (args[i].Equals("--lang", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    return args[i + 1].ToLower();
            string culture = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;
            return Locales.ContainsKey(culture) ? culture : "en";
        }

        private static void ShowSplashScreen()
        {
            string[] asciiLogo =
            {
        "                                                                 ",
        "                 ################                                ",
        "               ######################                            ",
        "              #######################                            ",
        "              ######################   ####                  #   ",
        "             #######  Win  #########   #######################   ",
        "            #######################   #######################    ",
        "            #######################  ########################    ",
        "           #######################   #######################     ",
        "          ########################  #######################      ",
        "          #######################   #######################      ",
        "         ###                ####   #######################       ",
        "            ##############        ########################       ",
        "        ######################     ######################        ",
        "       ########################       ################           ",
        "       #######################   ####                 ##         ",
        "      ########################  #######################          ",
        "      #######################  ########################          ",
        "     #######################   #######################           ",
        "     #######################  #######################            ",
        "    #######################   ######  dows  #########            ",
        "   #######################   #######################             ",
        "   ##                #####   ######################              ",
        "                            #######################              ",
        "                             #####################               ",
        "                                ###############                  ",
        "                                                                 "
    };

            Console.ForegroundColor = ConsoleColor.Cyan;
            foreach (string line in asciiLogo)
            {
                Console.WriteLine(line);
                Thread.Sleep(20);
            }

            Console.ForegroundColor = ConsoleColor.White;
            Console.WriteLine();
            Console.Write($" {_currentLocale["Loading"]}... ");

            int totalSteps = 50;
            int progressBarWidth = Console.WindowWidth - 2;
            if (progressBarWidth < 1) progressBarWidth = 1;

            // Запоминаем позицию строки, с которой начинаем прогресс-бар
            int startTop = Console.CursorTop;

            for (int i = 0; i <= totalSteps; i++)
            {
                int percent = i * 100 / totalSteps;
                int filled = (i * progressBarWidth) / totalSteps;

                // Устанавливаем курсор в начало строки
                Console.SetCursorPosition(0, startTop);

                string bar = new string('#', filled).PadRight(progressBarWidth);
                string output = $"[{bar}] {percent,3}%";
                Console.Write(output);

                // Стираем возможные "хвосты" от предыдущих выводов
                if (output.Length < Console.WindowWidth)
                    Console.Write(new string(' ', Console.WindowWidth - output.Length));

                Thread.Sleep(200);
            }
            Console.WriteLine(); // переводим строку по завершении
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($" {_currentLocale["Done"]}!              ");
            Console.ForegroundColor = _defaultForeground;
            Thread.Sleep(1500);
        }

        private static bool SetupWizard()
        {
            Console.Clear();
            Console.WriteLine("=== Мастер настройки DeepSeek_Expert Windows Console ===\n");

            Console.Write($"Введите путь к рабочей папке (Enter для текущей '{Directory.GetCurrentDirectory()}'): ");
            string workDir = Console.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(workDir))
                workDir = Directory.GetCurrentDirectory();
            else if (!Directory.Exists(workDir))
            {
                Console.WriteLine("Папка не существует. Будет использована текущая.");
                workDir = Directory.GetCurrentDirectory();
            }

            Console.WriteLine("\nВыберите тип файловой системы:");
            Console.WriteLine("1. Реальная файловая система");
            Console.WriteLine("2. Виртуальный диск (.vmwc)");
            Console.Write("Ваш выбор (1/2): ");
            string choice = Console.ReadLine()?.Trim();

            if (choice == "1")
            {
                _fileSystem = new RealFileSystem();
                _fileSystem.CurrentDirectory = workDir;
            }
            else if (choice == "2")
            {
                Console.Write("Введите путь к файлу .vmwc (или 'new' для создания нового): ");
                string vmwcPath = Console.ReadLine()?.Trim();
                if (vmwcPath?.ToLower() == "new")
                {
                    Console.Write("Введите имя для нового диска (без расширения): ");
                    string name = Console.ReadLine()?.Trim();
                    if (string.IsNullOrEmpty(name)) name = "disk";
                    vmwcPath = Path.Combine(workDir, name + ".vmwc");
                    Console.Write("Размер диска (МБ, по умолчанию 100): ");
                    if (!long.TryParse(Console.ReadLine(), out long size))
                        size = 100;
                    _virtualDisk = VmwcVirtualDisk.Create(vmwcPath, size);
                }
                else
                {
                    if (!File.Exists(vmwcPath))
                    {
                        Console.WriteLine("Файл не найден. Создать новый? (y/n): ");
                        if (Console.ReadKey(true).Key == ConsoleKey.Y)
                            _virtualDisk = VmwcVirtualDisk.Create(vmwcPath, 100);
                        else
                        {
                            Console.WriteLine("Настройка отменена.");
                            return false;
                        }
                    }
                    else
                    {
                        _virtualDisk = VmwcVirtualDisk.Open(vmwcPath);
                    }
                }
                _virtualDisk.Mount();
                _fileSystem = new VmwcFileSystem(_virtualDisk);
                _fileSystem.CurrentDirectory = _fileSystem.GetFullPath(".");
            }
            else
            {
                Console.WriteLine("Неверный выбор. Используется реальная ФС.");
                _fileSystem = new RealFileSystem();
                _fileSystem.CurrentDirectory = workDir;
            }

            Console.WriteLine($"\nТекущая папка: {_fileSystem.CurrentDirectory}");
            Console.Write("Нажмите любую клавишу для продолжения...");
            Console.ReadKey(true);
            return true;
        }

        private static void DrawHeader()
        {
            string border = " --------------------------- ";
            Console.WriteLine(border);
            Console.WriteLine(_currentLocale["HeaderLine1"]);
            Console.WriteLine(_currentLocale["HeaderLine2"]);
            Console.WriteLine(_currentLocale["HeaderLine3"]);
            Console.WriteLine(_currentLocale["HeaderLine4"]);
            Console.WriteLine(border);
            Console.WriteLine();
        }

        private static void RunCommandLoop()
        {
            string input;
            bool exitRequested = false;

            do
            {
                Console.ForegroundColor = _defaultForeground;
                string prompt = string.Format(_currentLocale["Prompt"], _fileSystem.CurrentDirectory);
                Console.Write(prompt + " ");
                input = Console.ReadLine()?.Trim();

                if (string.IsNullOrEmpty(input))
                    continue;

                var parts = ParseArguments(input);
                if (parts.Count == 0) continue;

                string command = parts[0].ToUpperInvariant();
                string arguments = input.Length > command.Length ? input.Substring(command.Length).Trim() : "";

                switch (command)
                {
                    case "HELP": ShowHelp(parts.Count > 1 ? parts[1] : null); break;
                    case "VER": Console.WriteLine(_currentLocale["Version"]); break;
                    case "CLS": Console.Clear(); DrawHeader(); break;
                    case "EXIT":
                        Console.WriteLine(_currentLocale["ExitMessage"]);
                        exitRequested = true;
                        break;
                    case "DIR": ExecuteDir(arguments); break;
                    case "CD":
                    case "CHDIR": ExecuteCd(arguments); break;
                    case "COPY": ExecuteCopy(arguments); break;
                    case "DEL":
                    case "ERASE": ExecuteDel(arguments); break;
                    case "ECHO":
                        {
                            string upperArgs = arguments.ToUpperInvariant();
                            if (upperArgs == "ON")
                            {
                                _echoEnabled = true;
                                Console.WriteLine(_currentLocale["EchoState"], _currentLocale["EchoOn"]);
                            }
                            else if (upperArgs == "OFF")
                            {
                                _echoEnabled = false;
                                Console.WriteLine(_currentLocale["EchoState"], _currentLocale["EchoOff"]);
                            }
                            else if (string.IsNullOrEmpty(arguments))
                            {
                                string state = _echoEnabled ? _currentLocale["EchoOn"] : _currentLocale["EchoOff"];
                                Console.WriteLine(_currentLocale["EchoState"], state);
                            }
                            else
                            {
                                // Все остальные формы (включая "echo Привет > file") идут в cmd.exe
                                ExecuteExternalCommand(input);
                            }
                        }
                        break;
                    case "DATE": Console.WriteLine(_currentLocale["Date"], DateTime.Now); break;
                    case "TIME": Console.WriteLine(_currentLocale["Time"], DateTime.Now); break;
                    case "LANG": ExecuteLang(arguments); break;
                    case "ATTRIB": ExecuteAttrib(arguments); break;
                    case "TYPE": ExecuteType(arguments); break;
                    case "MD":
                    case "MKDIR": ExecuteMkDir(arguments); break;
                    case "RD":
                    case "RMDIR": ExecuteRmDir(arguments); break;
                    case "REN":
                    case "RENAME": ExecuteRen(arguments); break;
                    case "MOVE": ExecuteMove(arguments); break;
                    case "TITLE": ExecuteTitle(arguments); break;
                    case "COLOR": ExecuteColor(arguments); break;
                    case "TREE": ExecuteTree(arguments); break;
                    case "REG": ExecuteReg(arguments); break;

                    case "CMD":
                        {
                            string workingDirCmd = GetPhysicalWorkingDirectory();

                            if (parts.Count == 1)
                            {
                                var process = new System.Diagnostics.Process
                                {
                                    StartInfo = new System.Diagnostics.ProcessStartInfo("cmd.exe")
                                    {
                                        WorkingDirectory = workingDirCmd,
                                        UseShellExecute = false
                                    }
                                };
                                process.Start();
                                process.WaitForExit();
                            }
                            else if (parts.Count >= 2 && parts[1].Equals("/C", StringComparison.OrdinalIgnoreCase))
                            {
                                string subCommand = input.Substring(input.IndexOf("/C", StringComparison.OrdinalIgnoreCase) + 2).Trim();
                                if (subCommand.StartsWith("\"") && subCommand.EndsWith("\""))
                                    subCommand = subCommand.Substring(1, subCommand.Length - 2);
                                ExecuteExternalCommand(subCommand);
                            }
                            else
                            {
                                Console.WriteLine("Неправильный синтаксис команды 'CMD'. Используйте 'CMD' или 'CMD /C <команда>'.");
                            }
                        }
                        break;

                    default:
                        // Все остальные команды идут в cmd.exe
                        ExecuteExternalCommand(input);
                        break;
                }
            } while (!exitRequested);
        }

        private static List<string> ParseArguments(string input)
        {
            var args = new List<string>();
            bool inQuotes = false;
            var current = new StringBuilder();
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (c == '"')
                {
                    inQuotes = !inQuotes;
                }
                else if (c == ' ' && !inQuotes)
                {
                    if (current.Length > 0)
                    {
                        args.Add(current.ToString());
                        current.Clear();
                    }
                }
                else
                {
                    current.Append(c);
                }
            }
            if (current.Length > 0)
                args.Add(current.ToString());
            return args;
        }

        // ==================== РЕАЛИЗАЦИЯ КОМАНД ====================

        private static void ExecuteDir(string args)
        {
            string path = _fileSystem.CurrentDirectory;
            string pattern = "*";
            string[] tokens = args.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 1 && !tokens[0].StartsWith("*") && !tokens[0].StartsWith("."))
            {
                path = tokens[0];
                if (tokens.Length >= 2) pattern = tokens[1];
            }
            else if (tokens.Length >= 1) pattern = tokens[0];

            try
            {
                if (!_fileSystem.DirectoryExists(path))
                {
                    Console.WriteLine(_currentLocale["CdError"]);
                    return;
                }

                Console.WriteLine(_currentLocale["DirHeader"], _fileSystem.GetFullPath(path));
                Console.WriteLine();

                var dirs = _fileSystem.GetDirectories(path);
                foreach (var d in dirs)
                    if (MatchesPattern(Path.GetFileName(d), pattern))
                        Console.WriteLine(_currentLocale["DirDir"], Path.GetFileName(d));

                var files = _fileSystem.GetFiles(path);
                long totalSize = 0;
                foreach (var f in files)
                {
                    if (!MatchesPattern(Path.GetFileName(f), pattern)) continue;
                    var fi = _fileSystem.GetFileInfo(f);
                    totalSize += fi.Length;
                    Console.WriteLine(_currentLocale["DirFile"], FormatFileSize(fi.Length), fi.Name);
                }

                if (dirs.Length == 0 && files.Length == 0)
                    Console.WriteLine(_currentLocale["DirNoFiles"]);
                else
                    Console.WriteLine($"\n {files.Length} файлов, {FormatFileSize(totalSize)}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"{_currentLocale["CopyError"]} {ex.Message}");
            }
        }

        private static bool MatchesPattern(string name, string pattern)
        {
            if (pattern == "*") return true;
            if (pattern.StartsWith("*") && pattern.EndsWith("*"))
                return name.Contains(pattern.Trim('*'));
            if (pattern.StartsWith("*"))
                return name.EndsWith(pattern.TrimStart('*'));
            if (pattern.EndsWith("*"))
                return name.StartsWith(pattern.TrimEnd('*'));
            return name.Equals(pattern, StringComparison.OrdinalIgnoreCase);
        }

        private static string FormatFileSize(long bytes)
        {
            string[] sizes = { "B", "KB", "MB", "GB" };
            double len = bytes;
            int order = 0;
            while (len >= 1024 && order < sizes.Length - 1)
            {
                order++;
                len /= 1024;
            }
            return $"{len:0.##} {sizes[order]}".PadLeft(10);
        }

        private static void ExecuteCd(string args)
        {
            if (string.IsNullOrEmpty(args))
            {
                Console.WriteLine(_currentLocale["CdSuccess"], _fileSystem.CurrentDirectory);
                return;
            }

            try
            {
                string newPath = args;
                if (args == "..")
                {
                    var parent = _fileSystem.GetDirectoryInfo(_fileSystem.CurrentDirectory).Parent;
                    newPath = parent?.FullName ?? _fileSystem.CurrentDirectory;
                }
                else if (!Path.IsPathRooted(args))
                {
                    newPath = _fileSystem.Combine(_fileSystem.CurrentDirectory, args);
                }
                _fileSystem.CurrentDirectory = newPath;
                Console.WriteLine(_currentLocale["CdSuccess"], _fileSystem.CurrentDirectory);
            }
            catch
            {
                Console.WriteLine(_currentLocale["CdError"]);
            }
        }

        private static void ExecuteCopy(string args)
        {
            var parts = ParseArguments(args);
            if (parts.Count < 2)
            {
                Console.WriteLine("Не указаны исходный и целевой файлы.");
                return;
            }
            try
            {
                _fileSystem.CopyFile(parts[0], parts[1]);
                Console.WriteLine(_currentLocale["CopySuccess"], parts[0], parts[1]);
            }
            catch (Exception ex)
            {
                Console.WriteLine(_currentLocale["CopyError"], ex.Message);
            }
        }

        private static void ExecuteDel(string args)
        {
            if (string.IsNullOrEmpty(args))
            {
                Console.WriteLine("Не указан файл для удаления.");
                return;
            }
            try
            {
                _fileSystem.DeleteFile(args);
                Console.WriteLine(_currentLocale["DelSuccess"], args);
            }
            catch (Exception ex)
            {
                Console.WriteLine(_currentLocale["DelError"], ex.Message);
            }
        }

        private static void ExecuteEcho(string args)
        {
            // Если аргументы пусты — показываем состояние ECHO
            if (string.IsNullOrEmpty(args))
            {
                string state = _echoEnabled ? _currentLocale["EchoOn"] : _currentLocale["EchoOff"];
                Console.WriteLine(_currentLocale["EchoState"], state);
                return;
            }

            string upperArgs = args.ToUpperInvariant();

            // Встроенные команды ON / OFF
            if (upperArgs == "ON")
            {
                _echoEnabled = true;
                Console.WriteLine(_currentLocale["EchoState"], _currentLocale["EchoOn"]);
                return;
            }
            if (upperArgs == "OFF")
            {
                _echoEnabled = false;
                Console.WriteLine(_currentLocale["EchoState"], _currentLocale["EchoOff"]);
                return;
            }

            // Проверяем, есть ли в строке оператор перенаправления
            int redirectIndex = args.IndexOf('>');
            if (redirectIndex >= 0)
            {
                // Есть перенаправление — отдаём команду целиком в cmd.exe
                // (можно также реализовать эмуляцию, но cmd.exe сделает всё корректно)
                ExecuteExternalCommand("echo " + args);
                return;
            }

            // Обычный вывод текста
            if (_echoEnabled)
            {
                Console.WriteLine(args);
            }
        }

        private static void ExecuteLang(string args)
        {
            if (string.IsNullOrEmpty(args))
            {
                Console.WriteLine(_currentLocale["LangSet"], _currentLocale["Title"].Split('[', ']')[1]);
                return;
            }
            string lang = args.ToLower();
            if (Locales.ContainsKey(lang))
            {
                _currentLocale = Locales[lang];
                Console.Title = _currentLocale["Title"];
                Console.WriteLine(_currentLocale["LangSet"], lang);
            }
            else Console.WriteLine(_currentLocale["LangUnknown"]);
        }

        private static void ExecuteAttrib(string args)
        {
            if (string.IsNullOrEmpty(args))
            {
                var files = _fileSystem.GetFiles(_fileSystem.CurrentDirectory);
                foreach (var f in files)
                {
                    var attr = _fileSystem.GetFileAttributes(f);
                    Console.WriteLine($"{GetAttributeString(attr)}  {Path.GetFileName(f)}");
                }
                return;
            }

            var parts = ParseArguments(args);
            string filename = parts[parts.Count - 1];
            string attrOp = parts.Count > 1 ? parts[0] : "";

            if (string.IsNullOrEmpty(attrOp) || (!attrOp.StartsWith("+") && !attrOp.StartsWith("-")))
            {
                if (_fileSystem.FileExists(filename))
                {
                    var attr = _fileSystem.GetFileAttributes(filename);
                    Console.WriteLine(_currentLocale["AttrHeader"], filename);
                    Console.WriteLine(GetAttributeString(attr));
                }
                else
                {
                    Console.WriteLine(_currentLocale["CdError"]);
                }
                return;
            }

            try
            {
                FileAttributes attr = _fileSystem.GetFileAttributes(filename);
                bool set = attrOp[0] == '+';
                char attrChar = char.ToUpper(attrOp[1]);
                FileAttributes flag;

                switch (attrChar)
                {
                    case 'R': flag = FileAttributes.ReadOnly; break;
                    case 'H': flag = FileAttributes.Hidden; break;
                    case 'S': flag = FileAttributes.System; break;
                    default: flag = (FileAttributes)0; break;
                }

                if (flag == 0)
                {
                    Console.WriteLine(_currentLocale["AttrInvalid"]);
                    return;
                }

                if (set)
                    attr |= flag;
                else
                    attr &= ~flag;

                _fileSystem.SetFileAttributes(filename, attr);
                Console.WriteLine(set ? _currentLocale["AttrSet"] : _currentLocale["AttrClear"],
                    flag.ToString(), filename);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"{_currentLocale["CopyError"]} {ex.Message}");
            }
        }

        private static string GetAttributeString(FileAttributes attr)
        {
            var sb = new StringBuilder();
            sb.Append((attr & FileAttributes.ReadOnly) != 0 ? 'R' : '-');
            sb.Append((attr & FileAttributes.Hidden) != 0 ? 'H' : '-');
            sb.Append((attr & FileAttributes.System) != 0 ? 'S' : '-');
            sb.Append((attr & FileAttributes.Archive) != 0 ? 'A' : '-');
            return sb.ToString();
        }

        private static void ExecuteType(string args)
        {
            if (string.IsNullOrEmpty(args))
            {
                Console.WriteLine("Не указан файл.");
                return;
            }

            try
            {
                string content = File.ReadAllText(_fileSystem.GetFullPath(args));
                Console.Write(content);
            }
            catch (Exception ex)
            {
                Console.WriteLine(_currentLocale["TypeError"], ex.Message);
            }
        }

        private static void ExecuteMkDir(string args)
        {
            if (string.IsNullOrEmpty(args))
            {
                Console.WriteLine("Не указано имя каталога.");
                return;
            }

            try
            {
                _fileSystem.CreateDirectory(args);
                Console.WriteLine(_currentLocale["MkDirSuccess"], args);
            }
            catch (Exception ex)
            {
                Console.WriteLine(_currentLocale["MkDirError"], ex.Message);
            }
        }

        private static void ExecuteRmDir(string args)
        {
            if (string.IsNullOrEmpty(args))
            {
                Console.WriteLine("Не указано имя каталога.");
                return;
            }

            try
            {
                _fileSystem.DeleteDirectory(args, true);
                Console.WriteLine(_currentLocale["RmDirSuccess"], args);
            }
            catch (Exception ex)
            {
                Console.WriteLine(_currentLocale["RmDirError"], ex.Message);
            }
        }

        private static void ExecuteRen(string args)
        {
            var parts = ParseArguments(args);
            if (parts.Count < 2)
            {
                Console.WriteLine("Не указаны исходное и новое имена.");
                return;
            }

            string source = parts[0];
            string dest = parts[1];

            try
            {
                _fileSystem.Move(source, dest);
                Console.WriteLine(_currentLocale["RenSuccess"], source, dest);
            }
            catch (Exception ex)
            {
                Console.WriteLine(_currentLocale["RenError"], ex.Message);
            }
        }

        private static void ExecuteMove(string args)
        {
            var parts = ParseArguments(args);
            if (parts.Count < 2)
            {
                Console.WriteLine("Не указаны исходный и целевой пути.");
                return;
            }

            string source = parts[0];
            string dest = parts[1];

            try
            {
                _fileSystem.Move(source, dest);
                Console.WriteLine(_currentLocale["MoveSuccess"], source, dest);
            }
            catch (Exception ex)
            {
                Console.WriteLine(_currentLocale["MoveError"], ex.Message);
            }
        }

        private static void ExecuteTitle(string args)
        {
            Console.Title = string.IsNullOrEmpty(args) ? "DeepSeek_Expert Console" : args;
            Console.WriteLine(_currentLocale["TitleSet"], Console.Title);
        }

        private static void ExecuteColor(string args)
        {
            if (args.Length != 2)
            {
                Console.WriteLine(_currentLocale["ColorInvalid"]);
                return;
            }

            try
            {
                char bgChar = args[0];
                char fgChar = args[1];
                ConsoleColor bg = (ConsoleColor)Convert.ToInt32(bgChar.ToString(), 16);
                ConsoleColor fg = (ConsoleColor)Convert.ToInt32(fgChar.ToString(), 16);
                Console.BackgroundColor = bg;
                Console.ForegroundColor = fg;
                _defaultBackground = bg;
                _defaultForeground = fg;
                Console.Clear();
                DrawHeader();
            }
            catch
            {
                Console.WriteLine(_currentLocale["ColorInvalid"]);
            }
        }

        private static void ExecuteTree(string args)
        {
            string path = string.IsNullOrEmpty(args) ? _fileSystem.CurrentDirectory : args;
            if (!_fileSystem.DirectoryExists(path))
            {
                Console.WriteLine(_currentLocale["CdError"]);
                return;
            }

            Console.WriteLine(_currentLocale["TreeHeader"], path);
            PrintDirectoryTree(path, "");
        }

        private static void PrintDirectoryTree(string path, string indent)
        {
            var dirs = _fileSystem.GetDirectories(path);
            for (int i = 0; i < dirs.Length; i++)
            {
                bool isLast = i == dirs.Length - 1;
                Console.WriteLine(indent + (isLast ? "└── " : "├── ") + Path.GetFileName(dirs[i]));
                PrintDirectoryTree(dirs[i], indent + (isLast ? "    " : "│   "));
            }
        }

        private static void ExecuteReg(string args)
        {
            if (string.IsNullOrEmpty(args) || args == "/?")
            {
                Console.WriteLine(_currentLocale["RegHelp"]);
                return;
            }

            var parts = ParseArguments(args);
            string subCommand = parts[0].ToUpper();
            switch (subCommand)
            {
                case "QUERY":
                    Console.WriteLine("REG QUERY эмуляция: (путь в реестре не реализован)");
                    break;
                case "ADD":
                    Console.WriteLine("REG ADD эмуляция");
                    break;
                case "DELETE":
                    Console.WriteLine("REG DELETE эмуляция");
                    break;
                default:
                    Console.WriteLine(_currentLocale["RegError"]);
                    break;
            }
        }

        private static void ShowHelp(string command)
        {
            if (string.IsNullOrEmpty(command))
            {
                Console.WriteLine(_currentLocale["Help"]);
                Console.WriteLine("  ATTRIB   Отображение или изменение атрибутов файлов.");
                Console.WriteLine("  CD       Смена текущего каталога.");
                Console.WriteLine("  CLS      Очистка экрана.");
                Console.WriteLine("  COLOR    Установка цветов консоли.");
                Console.WriteLine("  COPY     Копирование файлов.");
                Console.WriteLine("  DATE     Вывод текущей даты.");
                Console.WriteLine("  DEL      Удаление файлов.");
                Console.WriteLine("  DIR      Вывод списка файлов и папок.");
                Console.WriteLine("  ECHO     Вывод сообщений или управление эхом.");
                Console.WriteLine("  EXIT     Завершение работы консоли.");
                Console.WriteLine("  HELP     Справка по командам.");
                Console.WriteLine("  LANG     Смена языка интерфейса (ru/en/zh).");
                Console.WriteLine("  MD/MKDIR Создание каталога.");
                Console.WriteLine("  MOVE     Перемещение файлов или папок.");
                Console.WriteLine("  RD/RMDIR Удаление каталога.");
                Console.WriteLine("  REG      Работа с реестром (эмуляция).");
                Console.WriteLine("  REN      Переименование файлов или папок.");
                Console.WriteLine("  TIME     Вывод текущего времени.");
                Console.WriteLine("  TITLE    Изменение заголовка окна.");
                Console.WriteLine("  TREE     Отображение дерева папок.");
                Console.WriteLine("  TYPE     Вывод содержимого текстового файла.");
                Console.WriteLine("  VER      Версия системы.");
                Console.WriteLine("\nДля справки по конкретной команде: HELP <команда>");
                return;
            }

            switch (command.ToUpper())
            {
                case "DIR":
                    Console.WriteLine("Вывод списка файлов и подкаталогов в каталоге.\nDIR [путь] [маска]");
                    break;
                case "CD":
                    Console.WriteLine("Смена текущего каталога.\nCD [путь]");
                    break;
                case "ATTRIB":
                    Console.WriteLine("Отображение или изменение атрибутов файлов.\nATTRIB [+R|-R] [+H|-H] [+S|-S] [файл]");
                    break;
                case "COLOR":
                    Console.WriteLine("Установка цветов консоли.\nCOLOR [фон][текст]  (0-F)");
                    break;
                case "COPY":
                    Console.WriteLine("Копирование одного или нескольких файлов.\nCOPY источник цель");
                    break;
                case "DEL":
                    Console.WriteLine("Удаление одного или нескольких файлов.\nDEL файл");
                    break;
                case "ECHO":
                    Console.WriteLine("Вывод сообщений или переключение режима отображения команд.\nECHO [ON|OFF|сообщение]");
                    break;
                case "LANG":
                    Console.WriteLine("Смена языка интерфейса.\nLANG [ru|en|zh]");
                    break;
                case "MD":
                case "MKDIR":
                    Console.WriteLine("Создание каталога.\nMD [путь]");
                    break;
                case "RD":
                case "RMDIR":
                    Console.WriteLine("Удаление каталога.\nRD [путь]");
                    break;
                case "REN":
                case "RENAME":
                    Console.WriteLine("Переименование файлов или папок.\nREN старое_имя новое_имя");
                    break;
                case "MOVE":
                    Console.WriteLine("Перемещение файлов или папок.\nMOVE источник цель");
                    break;
                case "TITLE":
                    Console.WriteLine("Изменение заголовка окна.\nTITLE [строка]");
                    break;
                case "TREE":
                    Console.WriteLine("Графическое отображение структуры папок.\nTREE [путь]");
                    break;
                case "TYPE":
                    Console.WriteLine("Вывод содержимого текстового файла.\nTYPE файл");
                    break;
                case "REG":
                    Console.WriteLine("Работа с реестром (эмуляция).\nREG QUERY|ADD|DELETE");
                    break;
                default:
                    Console.WriteLine("Справка по данной команде отсутствует.");
                    break;
            }
        }
    }
}