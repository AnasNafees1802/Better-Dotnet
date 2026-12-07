namespace Fx;
static class Misc
{
    static void Log(Microsoft.Extensions.Logging.ILogger log, string t)
    {
        log.LogInformation("Bearer {Token}", t);
        var when = System.DateTime.Now; // audit-ignore DAT001 legacy report clock
        var other = System.DateTime.Now;
        try { Run(); }
        catch (System.Exception)
        {
        }
    }
    static void Run() { }
}