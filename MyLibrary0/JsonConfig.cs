using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;
using System.Threading.Tasks;
using System.Windows;

namespace MyLibrary0
{
    public class JsonConfig
    {
        static JsonSerializerOptions options;

        static JsonConfig()
        {
            options = new JsonSerializerOptions();
            options.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(UnicodeRanges.All);
        }

        /// <summary>
        /// 序列化操作  
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="obj"></param>
        static public void Save<T>(T obj, string filename = "config")
        {
            string _filePath = AppDomain.CurrentDomain.BaseDirectory + $"\\Config\\{filename}.json";
            FileInfo fi = new FileInfo(_filePath);
            if (!Directory.Exists(fi.DirectoryName))
            {
                Directory.CreateDirectory(fi.DirectoryName);
            }


            //StreamWriter yamlWriter = File.CreateText(_filePath);


            string str = System.Text.Json.JsonSerializer.Serialize(obj, options);
            str = JsonHelper.FormatJson(str);
            File.WriteAllText(_filePath, str);



            //Serializer yamlSerializer = new Serializer();
            //yamlSerializer.Serialize(yamlWriter, obj);
            //yamlWriter.Close();
        }

        /// <summary>先写同目录临时文件，再替换配置；失败时保留原文件。</summary>
        public static void SaveAtomic<T>(T obj, string filename)
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Config", filename + ".json");
            string content = JsonHelper.FormatJson(JsonSerializer.Serialize(obj, options));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, content);
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
            }
        }

        /// <summary>
        /// 泛型反序列化操作
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <returns></returns>
        /// <exception cref="FileNotFoundException"></exception>
        static public T Read<T>(string filename = "config") where T : class, new()
        {
            string _filePath = AppDomain.CurrentDomain.BaseDirectory + $"\\Config\\{filename}.json";
            if (!File.Exists(_filePath))
            {
                return default;
            }


            //读取持久化对象  
            try
            {
                T info = JsonSerializer.Deserialize<T>(File.ReadAllText(_filePath));

                return info;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
                return default;
            }
        }
    }
    public class JsonHelper
    {
        private const string INDENT_STRING = "    ";
        public static string FormatJson(string str)
        {
            var indent = 0;
            var quoted = false;
            var sb = new StringBuilder();
            for (var i = 0; i < str.Length; i++)
            {
                var ch = str[i];
                switch (ch)
                {
                    case '{':
                    case '[':
                        sb.Append(ch);
                        if (!quoted)
                        {
                            sb.AppendLine();
                            Enumerable.Range(0, ++indent).MyForEach(item => sb.Append(INDENT_STRING));
                        }
                        break;
                    case '}':
                    case ']':
                        if (!quoted)
                        {
                            sb.AppendLine();
                            Enumerable.Range(0, --indent).MyForEach(item => sb.Append(INDENT_STRING));
                        }
                        sb.Append(ch);
                        break;
                    case '"':
                        sb.Append(ch);
                        bool escaped = false;
                        var index = i;
                        while (index > 0 && str[--index] == '\\')
                            escaped = !escaped;
                        if (!escaped)
                            quoted = !quoted;
                        break;
                    case ',':
                        sb.Append(ch);
                        if (!quoted)
                        {
                            sb.AppendLine();
                            Enumerable.Range(0, indent).MyForEach(item => sb.Append(INDENT_STRING));
                        }
                        break;
                    case ':':
                        sb.Append(ch);
                        if (!quoted)
                            sb.Append(" ");
                        break;
                    default:
                        sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }



    }

    public static class Extensions
    {
        public static void MyForEach<T>(this IEnumerable<T> ie, Action<T> action)
        {
            foreach (var i in ie)
            {
                action(i);
            }
        }
    }
    public static class DeepCopy
    {
        public static T DeepCopyByJson<T>(T obj)
        {
            if (obj == null) return default;
            string str = JsonSerializer.Serialize(obj);
            return JsonSerializer.Deserialize<T>(str);
        }
    }
}
