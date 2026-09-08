using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace MyVision.Models.Tools
{
    public class RegexTool
    {
        //获取标签中的内容
        public static string GetP(string str, string p_name)
        {
            if (!str.Contains(p_name))
            {
                return null;
            }
            return Regex.Match(str, $"(?<=<{p_name}>)(.|\n)*(?=</{p_name}>)").Value;
        }


        //寻找字符串中的json
        public static string GetJson(string str)
        {

            return Regex.Match(str, "({)(.|\n)*(})").Value;
        }

        //json根据key获取value的值
        public static string GetJValue(string str_json, string key_name, bool isStringType = true, bool ignoreCase = false)
        {
            //如果是数字或者布尔类型，就不需要加双引号
            //string pattern = (isStringType == true) ? $"(?<=\"{key_name}\"\\s*:\\s*\")((.|\n)*?(?=\"))" : $"(?<=\"{key_name}\"\\s*:\\s*)(true|false|\\d+)";
            //string pattern = (isStringType == true) ? $"(?<=\"{key_name}\"\\s*:\\s*\")((.|\n)*?(?=\"))" : $"(?<=\"{key_name}\"\\s*:\\s*)(true|false|\\d+\\.\\d+|\\d+)";
            string pattern = (isStringType == true) ? $"(?<=\"{key_name}\"\\s*:\\s*\")((.|\n)*?(?=\"))" : $"(?<=\"{key_name}\"\\s*:\\s*)(true|false|-?\\d+\\.\\d+|-?\\d+)";

            if (ignoreCase)//忽略大小写
            {
                Match match = Regex.Match(str_json, pattern, RegexOptions.IgnoreCase);
                return match.Value;
            }
            else
            {
                Match match = Regex.Match(str_json, pattern);
                return match.Value;
            }


        }

        //json替换key对应的value的值
        public static string ReplaceJValue(string str_json, string key_name, string replacement, bool isStringType = true, bool ignoreCase = false)
        {
            string pattern = (isStringType == true) ? $"(?<=\"{key_name}\"\\s*:\\s*\")((.|\n)*?(?=\"))" : $"(?<={key_name}\\s*:\\s*\")((.|\n)*?(?=\"))";
            if (ignoreCase)
            {
                if (!str_json.ToLower().Contains(key_name.ToLower()))
                {
                    return null;
                }
                return Regex.Replace(str_json, pattern, replacement, RegexOptions.IgnoreCase);
            }
            else
            {
                if (!str_json.Contains(key_name))
                {
                    return null;
                }
                return Regex.Replace(str_json, pattern, replacement);
            }
        }
    }
}
