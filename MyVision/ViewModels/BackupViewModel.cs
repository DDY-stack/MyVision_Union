using Microsoft.WindowsAPICodePack.Dialogs;
using MyVision.Models;
using Prism.Commands;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace MyVision.ViewModels
{
    public class BackupViewModel: BaseDialogViewModel
    {
        public DelegateCommand SelectFolderCmd { get; set; }
        public DelegateCommand BackupCmd { get; set; }
        public DelegateCommand OpenFolderCmd { get; set; }

        public BackupViewModel()
        {
            Title = "参数备份";
            SelectFolderCmd = new DelegateCommand(() =>
            {
                try
                {
                    var dialog = new CommonOpenFileDialog();
                    dialog.IsFolderPicker = true;
                    if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
                    {
                        GlobalData.Instance.sysInfo.BackupFilePath = dialog.FileName;
                    }
                    GlobalData.Instance.Save();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });
            BackupCmd = new DelegateCommand(() =>
            {
                try
                {
                    if (Directory.Exists(GlobalData.Instance.sysInfo.BackupFilePath))
                    {
                        string folderPath = Path.Combine(GlobalData.Instance.sysInfo.BackupFilePath, $"{DateTime.Now:yyyyMMdd_HHmmss}");
                        Directory.CreateDirectory(folderPath);
                        CopyAll($"{AppDomain.CurrentDomain.BaseDirectory}Config", folderPath);
                        MessageBox.Show("备份成功");
                    }
                    else
                    {
                        Console.WriteLine("备份路径不存在");
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });
            OpenFolderCmd= new DelegateCommand(() =>
            {
                try
                {
                    Process p = new Process();
                    p.StartInfo.UseShellExecute = true;
                    p.StartInfo.FileName = GlobalData.Instance.sysInfo.BackupFilePath;
                    p.Start();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });
        }


        /// <summary>
        /// 复制整个目录：文件 + 所有文件夹 + 子文件夹
        /// </summary>
        /// <param name="sourceDir">源目录</param>
        /// <param name="targetDir">目标目录</param>
        public static void CopyAll(string sourceDir, string targetDir)
        {
            // 1. 检查源目录是否存在
            if (!Directory.Exists(sourceDir))
            {
                Console.WriteLine("源目录不存在！");
                return;
            }

            // 2. 创建目标目录（不存在就自动创建）
            Directory.CreateDirectory(targetDir);

            // 3. 复制当前目录下的所有文件
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string fileName = Path.GetFileName(file);
                string destFile = Path.Combine(targetDir, fileName);
                File.Copy(file, destFile, overwrite: true); // 覆盖同名文件
            }

            // 4. 复制所有子目录（递归）
            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                string dirName = new DirectoryInfo(subDir).Name;
                string destDir = Path.Combine(targetDir, dirName);
                CopyAll(subDir, destDir); // 递归复制
            }
        }
    }
}
