using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClipSave;

internal static class RetryFlowTests
{
    sealed class Fixture : ITransport
    {
        public int[] Tries = new int[4];
        public Reply Send(Uri uri, bool media, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var id = uri.AbsolutePath.Trim('/').Split('/').Last();
            int n;
            if (media || uri.AbsolutePath != "/share/video/"+id+"/" ||
                !Int32.TryParse(id, out n) || n<1 || n>3)
                throw new InvalidOperationException("Unexpected request");
            if (++Tries[n] < n) throw new WebException("Temporary failure");
            var json = new JavaScriptSerializer();
            var data = Encoding.UTF8.GetBytes(json.Serialize(new {
                aweme_id=id, aweme_type=163, article_info=new { article_id=id,
                    article_title="散步手记 "+n, has_more=false,
                    article_content=json.Serialize(new {markdown="今天是第"+n+"天。"}) }
            }));
            return new Reply { Status=200, Length=data.Length, ContentType="application/json",
                Body=new MemoryStream(data) };
        }
    }

    static void Wait(Task job)
    {
        if (!job.IsCompleted)
        {
            var frame=new DispatcherFrame();
            job.ContinueWith(t=>frame.Continue=false,TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.PushFrame(frame);
        }
        job.GetAwaiter().GetResult();
    }

    static void Click(Window w,string name)
    {
        var b=(Button)w.FindName(name);
        if(!b.IsEnabled) throw new Exception(name+" disabled");
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    [STAThread] public static int Main()
    {
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var folder=Path.Combine(Path.GetTempPath(),"shiying-retry-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(70) };
        try
        {
            var fixture=new Fixture();
            var screen=new Screen(folder,()=>fixture);
            var main=screen.Window;
            var status=(TextBlock)main.FindName("Status");
            var button=(Button)main.FindName("BatchIssues");
            var input=(TextBox)main.FindName("Input");
            input.Text=String.Join("\r\n",Enumerable.Range(1,3).Select(n=>
                "https://www.douyin.com/video/"+n.ToString("D19")+" 散步手记 "+n));
            int step=0;
            Exception error=null;
            timer.Tick+=delegate
            {
                foreach(var w in app.Windows.OfType<Window>().Where(w=>w.IsVisible&&w!=main).ToArray())
                {
                    try
                    {
                        if (step==0 && w.FindName("PickerRoot")!=null)
                        {
                            ++step;
                            Click(w,"PickAll");
                            Click(w,"StartBatch");
                        }
                        else
                        {
                            var list=w.FindName("Issues") as ListBox;
                            if (list==null || step<1 || step>3 || list.Items.Count!=(step==3?1:2))
                                throw new Exception("Unexpected retry list at "+step);
                            ++step;
                            Click(w,step==2?"CancelRetry":"RetrySelected");
                        }
                    }
                    catch(Exception ex){ error=ex; if(w.IsVisible)w.Close(); }
                }
            };
            timer.Start();
            Wait(screen.Start());
            if(error!=null)throw error;
            if(step!=2 || button.Visibility!=Visibility.Visible || !button.IsEnabled ||
               !status.Text.Contains("失败 2"))throw new Exception("Missing batch summary: "+status.Text);
            input.Clear();
            if(button.Visibility!=Visibility.Visible)throw new Exception("Clearing input discarded issues.");
            Wait(screen.ReviewIssues());
            if(error!=null)throw error;
            if(step!=4 || button.Visibility!=Visibility.Collapsed ||
               !status.Text.Contains("已保存 3 / 3") || Directory.GetFiles(folder,"*.txt").Length!=3 ||
               !fixture.Tries.SequenceEqual(new[]{0,1,2,3}))
                throw new Exception("Retry mismatch: "+status.Text+" attempts="+String.Join(",",fixture.Tries));
            main.Close();
            Console.WriteLine("PASS retry flow: 3 posts, 2 failures, reopen, 1 failure, 0 failures. Attempts 1/2/3.");
            return 0;
        }
        catch(Exception ex){Console.WriteLine(ex);return 1;}
        finally
        {
            timer.Stop();
            app.Shutdown();
            Directory.Delete(folder,true);
        }
    }
}
