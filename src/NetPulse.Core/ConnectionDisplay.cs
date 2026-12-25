using System.Net;

namespace NetPulse.Core;

public sealed record ConnectionEndpoint(string Address, int Port)
{
    public static ConnectionEndpoint Parse(string value)
    {
        int colon = value.LastIndexOf(':');
        if (colon < 0 || !int.TryParse(value[(colon + 1)..], out int port) || port is < 0 or > 65535)
            return new(value, 0);
        return new(value[..colon].Trim('[', ']'), port);
    }
}

// Полный ключ сокета: состояние и имя процесса могут обновляться отдельно.
public readonly record struct ConnectionIdentity(uint Pid, string Protocol, string Local, string Remote)
{
    public static ConnectionIdentity From(ConnectionInfo connection)
        => new(connection.Pid, connection.Protocol, connection.Local, connection.Remote);
}

public static class ConnectionDisplay
{
    // Таблицы Windows не гарантируют порядок. Считаем повторы, а не только
    // уникальные значения: одинаковые UDP-сокеты не должны теряться.
    public static bool SameSnapshot<T>(IReadOnlyList<T> current, IReadOnlyList<T> next) where T : notnull
    {
        if (current.Count != next.Count) return false;
        int first = 0, last = current.Count - 1;
        var equality = EqualityComparer<T>.Default;
        while (first <= last && equality.Equals(current[first], next[first])) first++;
        while (last > first && equality.Equals(current[last], next[last])) last--;
        if (first >= last) return first > last;
        var counts = new Dictionary<T, int>();
        for (int i = first; i <= last; i++)
            counts[current[i]] = counts.GetValueOrDefault(current[i]) + 1;
        for (int i = first; i <= last; i++)
        {
            if (!counts.TryGetValue(next[i], out int count) || count == 0) return false;
            counts[next[i]] = count - 1;
        }
        return true;
    }

    private enum EditKind { Insert, Remove, Replace }

    // Планируем ограниченное число изменений до публикации уведомлений.
    // Длинный неизменившийся хвост не пересоздаётся при вставке в начале.
    // При крупной перестройке оставляем коллекцию нетронутой для Reset.
    public static bool TryReconcile<T, TKey>(IList<T> current, IReadOnlyList<T> desired,
        Func<T, TKey> identity, int maxChanges = 16) where T : notnull
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxChanges);
        if (Math.Abs(current.Count - desired.Count) > maxChanges) return false;
        var equality = EqualityComparer<T>.Default;
        var keys = EqualityComparer<TKey>.Default;
        var edits = new List<(EditKind Kind, int Index, int DesiredIndex)>();
        int old = 0, next = 0;
        while (old < current.Count || next < desired.Count)
        {
            if (old < current.Count && next < desired.Count && equality.Equals(current[old], desired[next]))
            {
                old++; next++;
                continue;
            }
            if (edits.Count == maxChanges) return false;
            if (old == current.Count)
            {
                edits.Add((EditKind.Insert, next, next));
                next++;
            }
            else if (next == desired.Count)
            {
                edits.Add((EditKind.Remove, next, -1));
                old++;
            }
            else if (keys.Equals(identity(current[old]), identity(desired[next])))
            {
                // Та же идентичность сокета, но другое состояние/метаданные.
                edits.Add((EditKind.Replace, next, next));
                old++; next++;
            }
            else
            {
                // Ищем ближайшее выравнивание двух последовательностей в
                // оставшемся бюджете. Равные ключи потребляются по одному.
                int budget = maxChanges - edits.Count;
                int delete = 0, insert = 0;
                var oldKey = identity(current[old]);
                var newKey = identity(desired[next]);
                for (int distance = 1; distance <= budget; distance++)
                {
                    if (old + distance < current.Count && keys.Equals(identity(current[old + distance]), newKey))
                        delete = distance;
                    if (next + distance < desired.Count && keys.Equals(oldKey, identity(desired[next + distance])))
                        insert = distance;
                    if (delete != 0 || insert != 0) break;
                }
                if (insert != 0 && delete == 0)
                {
                    edits.Add((EditKind.Insert, next, next));
                    next++;
                }
                else
                {
                    edits.Add((EditKind.Remove, next, -1));
                    old++;
                }
            }
        }
        foreach (var edit in edits)
        {
            switch (edit.Kind)
            {
                case EditKind.Insert: current.Insert(edit.Index, desired[edit.DesiredIndex]); break;
                case EditKind.Remove: current.RemoveAt(edit.Index); break;
                case EditKind.Replace: current[edit.Index] = desired[edit.DesiredIndex]; break;
            }
        }
        return true;
    }
    public static void Reconcile<T>(IList<T> current, IReadOnlyList<T> desired, Action<int, int> move) where T : notnull
    {
        var wanted = desired.ToHashSet();
        for (int i = current.Count - 1; i >= 0; i--)
            if (!wanted.Contains(current[i])) current.RemoveAt(i);
        for (int i = 0; i < desired.Count; i++)
        {
            if (i < current.Count && EqualityComparer<T>.Default.Equals(current[i], desired[i])) continue;
            int existing = -1;
            for (int j = i + 1; j < current.Count; j++)
                if (EqualityComparer<T>.Default.Equals(current[j], desired[i])) { existing = j; break; }
            if (existing >= 0) move(existing, i);
            else current.Insert(i, desired[i]);
        }
        while (current.Count > desired.Count) current.RemoveAt(current.Count - 1);
    }

    public static bool IsLocal(ConnectionEndpoint remote, IReadOnlySet<string> localAddresses)
        => remote.Port != 0 && (IPAddress.TryParse(remote.Address, out var ip) && IPAddress.IsLoopback(ip)
            || localAddresses.Contains(remote.Address));

    public static bool Matches(ConnectionInfo connection, string query)
        => string.IsNullOrWhiteSpace(query) || string.Join(" ", connection.Application, connection.Path,
            connection.Pid, connection.Protocol, connection.Local, connection.Remote, connection.State)
            .Contains(query.Trim(), StringComparison.OrdinalIgnoreCase);
}
