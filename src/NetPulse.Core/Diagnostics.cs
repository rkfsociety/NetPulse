using System.ComponentModel;

namespace NetPulse.Core;

public static class Diagnostics
{
    public static string Describe(string stage, Exception error)
    {
        int? code = error switch
        {
            Win32Exception native => native.NativeErrorCode,
            _ => null
        };
        string advice = code switch
        {
            10043 => "Проверьте сетевые адаптеры и их драйверы.",
            1223 => "Запуск отменён в запросе UAC.",
            5 => "Подтвердите запрос UAC и проверьте права доступа.",
            577 or 1275 => "Проверьте журнал безопасности Windows с администратором. Не отключайте защиту Windows.",
            1753 => "Проверьте службу Base Filtering Engine с администратором.",
            _ => "Проверьте комплектность пакета и журнал Windows при повторении ошибки."
        };
        return $"Этап: {stage}{(code is null ? "" : $", код {code}")}. {error.Message} {advice}";
    }
}
