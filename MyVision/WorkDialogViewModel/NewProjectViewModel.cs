using MyVision.Models;
using MyVision.ViewModels;
using Prism.Commands;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace MyVision.WorkDialogViewModel
{
    public class NewProjectViewModel : BaseDialogViewModel
    {
        private bool _IsCopy = false;
        public bool IsCopy
        {
            get { return _IsCopy; }
            set { SetProperty(ref _IsCopy, value); }
        }
        private string _NewProjectName = "";
        public string NewProjectName
        {
            get { return _NewProjectName; }
            set { SetProperty(ref _NewProjectName, value); }
        }
        private string _SelectedProject = "";
        public string SelectedProject
        {
            get { return _SelectedProject; }
            set { SetProperty(ref _SelectedProject, value); }
        }

        public DelegateCommand CreateProjectCmd { get; set; }

        public NewProjectViewModel()
        {
            Title = "新建项目";
            CreateProjectCmd = new DelegateCommand(() =>
            {
                try
                {
                    if (GlobalData.Instance.ProjectList.Any(x => x == NewProjectName))
                    {
                        MessageBox.Show("项目名称已存在，请重新输入！");
                        return;
                    }
                    else
                    {
                        Directory.CreateDirectory(AppDomain.CurrentDomain.BaseDirectory + "Config\\" + NewProjectName);
                        GlobalData.Instance.ProjectList.Add(NewProjectName);
                        if (IsCopy)
                        {
                            string[] files = Directory.GetFiles(AppDomain.CurrentDomain.BaseDirectory + "Config\\" + SelectedProject);

                            foreach (string filePath in files)
                            {
                                string fileName = Path.GetFileName(filePath);
                                string destFilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory + "Config\\" + NewProjectName, fileName);
                                File.Copy(filePath, destFilePath, true);
                            }
                        }
                        else
                        {
                            GlobalData.Instance.Save();
                        }
                        GlobalData.Instance.LoadProject(NewProjectName);
                        OnDialogClosed();
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });
        }
    }
}
