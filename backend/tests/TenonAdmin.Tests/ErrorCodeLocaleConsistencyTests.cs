using System.Reflection;
using System.Text;
using TenonAdmin.Core;
using TenonAdmin.Integration;
using TenonAdmin.Workflow;

namespace TenonAdmin.Tests;

/// <summary>
/// 后端错误码(<see cref="ErrorCode"/> / <see cref="WorkflowErrorCode"/> / <see cref="IntegrationErrorCode"/>)
/// 对应的语义键或 <c>error.code.&lt;数字&gt;</c> 必须同时存在于双前端(Vue <c>web/</c> 与 React <c>web-react/</c>)
/// 的 <c>zh-CN.ts</c> 与 <c>en-US.ts</c> 中。
/// <para>通过字符扫描解析 TS 词典对象的完整点分路径，避免“仅按叶子名子串匹配”在 <c>notFound</c>、
/// <c>codeExists</c> 等重名键上产生假阳性。仓库根目录不可见时(独立打包)静默跳过。</para>
/// </summary>
public class ErrorCodeLocaleConsistencyTests
{
    private static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var webZh = Path.Combine(dir.FullName, "web", "src", "locales", "zh-CN.ts");
            var reactZh = Path.Combine(dir.FullName, "web-react", "src", "locales", "zh-CN.ts");
            if (File.Exists(webZh) || File.Exists(reactZh)) return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }

    private static IEnumerable<(string Source, string Key)> CollectAllExpectedMsgKeys()
    {
        foreach (var code in Enum.GetValues<ErrorCode>())
        {
            var key = code.GetMsgKey();
            if (!string.IsNullOrEmpty(key))
                yield return ($"ErrorCode.{code}({(int)code})", key);
        }

        foreach (var (prefix, type) in new[]
        {
            ("WorkflowErrorCode", typeof(WorkflowErrorCode)),
            ("IntegrationErrorCode", typeof(IntegrationErrorCode)),
        })
        {
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (!field.IsLiteral || field.IsInitOnly || field.FieldType != typeof(int)) continue;
                var num = (int)field.GetRawConstantValue()!;
                var key = ((ErrorCode)num).GetMsgKey();
                yield return ($"{prefix}.{field.Name}({num})", key);
            }
        }
    }

    /// <summary>
    /// 从 TypeScript <c>export default { ... }</c> 词典文件中解析全部叶子节点的完整点分路径。
    /// 跳过单行/块级注释，支持标识符键、单/双引号键、数字键、数组与多段字符串拼接字面量。
    /// </summary>
    internal static HashSet<string> ParseDottedLeafKeys(string tsSource)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var exportIdx = tsSource.IndexOf("export default", StringComparison.Ordinal);
        if (exportIdx < 0) return keys;

        var i = tsSource.IndexOf('{', exportIdx);
        if (i < 0) return keys;
        i++; // 进入根对象内部

        var n = tsSource.Length;
        var stack = new List<string>();

        void SkipWsAndComments()
        {
            while (i < n)
            {
                var ch = tsSource[i];
                if (ch is ' ' or '\t' or '\r' or '\n') { i++; continue; }
                if (ch == '/' && i + 1 < n && tsSource[i + 1] == '/')
                {
                    i += 2;
                    while (i < n && tsSource[i] != '\n') i++;
                    continue;
                }
                if (ch == '/' && i + 1 < n && tsSource[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < n && !(tsSource[i] == '*' && tsSource[i + 1] == '/')) i++;
                    i += 2;
                    continue;
                }
                break;
            }
        }

        void SkipString(char quote)
        {
            i++;
            while (i < n)
            {
                if (tsSource[i] == '\\') { i += 2; continue; }
                if (tsSource[i] == quote) { i++; return; }
                i++;
            }
        }

        string? ReadKey()
        {
            SkipWsAndComments();
            if (i >= n) return null;
            var ch = tsSource[i];
            if (ch is '\'' or '"')
            {
                i++;
                var sb = new StringBuilder();
                while (i < n)
                {
                    if (tsSource[i] == '\\' && i + 1 < n)
                    {
                        sb.Append(tsSource[i + 1]);
                        i += 2;
                        continue;
                    }
                    if (tsSource[i] == ch) { i++; break; }
                    sb.Append(tsSource[i++]);
                }
                return sb.ToString();
            }
            var start = i;
            while (i < n && (char.IsLetterOrDigit(tsSource[i]) || tsSource[i] is '_' or '$')) i++;
            return i > start ? tsSource[start..i] : null;
        }

        bool IsObjectValue()
        {
            SkipWsAndComments();
            if (i >= n) return false;
            var ch = tsSource[i];
            if (ch == '{') { i++; return true; }
            if (ch == '[')
            {
                var depth = 1;
                i++;
                while (i < n && depth > 0)
                {
                    SkipWsAndComments();
                    if (i >= n) break;
                    var c = tsSource[i];
                    if (c is '\'' or '"' or '`') { SkipString(c); continue; }
                    if (c == '[') depth++;
                    else if (c == ']') depth--;
                    i++;
                }
                return false;
            }
            if (ch is '\'' or '"' or '`')
            {
                SkipString(ch);
                while (true)
                {
                    SkipWsAndComments();
                    if (i < n && tsSource[i] == '+')
                    {
                        i++;
                        SkipWsAndComments();
                        if (i < n && tsSource[i] is '\'' or '"' or '`')
                        {
                            SkipString(tsSource[i]);
                            continue;
                        }
                    }
                    break;
                }
                return false;
            }
            while (i < n && tsSource[i] is not ',' and not '}') i++;
            return false;
        }

        while (i < n)
        {
            SkipWsAndComments();
            if (i >= n) break;
            if (tsSource[i] == '}')
            {
                i++;
                if (stack.Count == 0) break;
                stack.RemoveAt(stack.Count - 1);
                SkipWsAndComments();
                if (i < n && tsSource[i] == ',') i++;
                continue;
            }
            if (tsSource[i] == ',') { i++; continue; }

            var key = ReadKey();
            if (key is null) { i++; continue; }

            SkipWsAndComments();
            if (i < n && tsSource[i] == ':') i++;

            if (IsObjectValue())
            {
                stack.Add(key);
            }
            else
            {
                var fullKey = stack.Count > 0 ? string.Join('.', stack) + "." + key : key;
                keys.Add(fullKey);
                SkipWsAndComments();
                if (i < n && tsSource[i] == ',') i++;
            }
        }

        return keys;
    }

    [Fact]
    public void Parser_resolves_exact_dotted_paths_without_leaf_collision_false_positive()
    {
        const string sample = """
            // header comment
            export default {
              error: {
                /* block comment with fake: { key: 'x' } */
                user: { notFound: '用户不存在 // 非注释: {a}', 'quoted-key': "v" },
                code: {
                  48028: '请求标识无效',
                },
              },
              tags: ['a', 'b'],
            }
            """;

        var keys = ParseDottedLeafKeys(sample);
        Assert.Contains("error.user.notFound", keys);
        Assert.Contains("error.user.quoted-key", keys);
        Assert.Contains("error.code.48028", keys);
        Assert.Contains("tags", keys);
        // 即使 user.notFound 存在，未定义的 notice.notFound 绝不能被误判为已翻译
        Assert.DoesNotContain("error.notice.notFound", keys);
    }

    [Fact]
    public void Every_error_code_msgkey_is_translated_in_both_frontends_and_locales()
    {
        var root = FindRepoRoot();
        if (root is null) return;   // 独立打包场景无前端目录 → 跳过,交由 CI 全量检出时守

        var expected = CollectAllExpectedMsgKeys().ToList();
        var targets = new[]
        {
            ("web", Path.Combine(root, "web", "src", "locales")),
            ("web-react", Path.Combine(root, "web-react", "src", "locales")),
        };

        var missing = new List<string>();
        foreach (var (frontend, localeDir) in targets)
        {
            foreach (var fileName in new[] { "zh-CN.ts", "en-US.ts" })
            {
                var filePath = Path.Combine(localeDir, fileName);
                Assert.True(File.Exists(filePath), $"缺少前端词典文件: {filePath}");

                var actualKeys = ParseDottedLeafKeys(File.ReadAllText(filePath));
                foreach (var (source, msgKey) in expected)
                {
                    if (!actualKeys.Contains(msgKey))
                        missing.Add($"{frontend}/{fileName} 缺 {msgKey} ← {source}");
                }
            }
        }

        Assert.True(missing.Count == 0, "以下错误码缺少 i18n 文案:\n" + string.Join("\n", missing));
    }
}
