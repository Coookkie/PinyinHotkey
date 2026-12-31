using System;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;

sealed class PinyinHotkey_Service : ServiceBase {
    public const string Name = "PinyinHotkey_Service";
    const string DesktopTask = "PinyinHotkey-Service-Desktop";
    const string TaskManagerTask = "PinyinHotkey-Service-TaskManager";
    Timer startTimer;

    public PinyinHotkey_Service() {
        ServiceName = Name;
        CanStop = true;
    }

    protected override void OnStart(string[] args) {
        // Logon triggers cover future sessions. A demand start covers a user
        // who is already logged on when the service is started or restarted.
        startTimer = new Timer(StartTasks, null, 1500, Timeout.Infinite);
    }

    protected override void OnStop() {
        if (startTimer != null) startTimer.Dispose();
    }

    static void StartTasks(object state) {
        try {
            dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
            scheduler.Connect();
            dynamic folder = scheduler.GetFolder("\\");
            StartTask(folder, DesktopTask);
            StartTask(folder, TaskManagerTask);
        } catch (COMException) {
            // The logon trigger is independent of this demand-start attempt.
        }
    }

    static void StartTask(dynamic folder, string name) {
        try {
            dynamic task = folder.GetTask(name);
            task.Run(null);
        } catch (COMException) {
            // No interactive token exists while the configured user is signed out.
        }
    }
}
