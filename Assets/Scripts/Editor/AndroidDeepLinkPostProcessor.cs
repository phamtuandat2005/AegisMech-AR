#if UNITY_EDITOR && UNITY_ANDROID
using System.IO;
using System.Xml;
using UnityEditor.Android;

namespace MechChess.Editor
{
    /// <summary>
    /// Injects the aegismech://lichess-callback deep link intent-filter into the generated
    /// AndroidManifest.xml without overwriting Unity's default ARCore/Camera/Internet manifest entries.
    /// </summary>
    public class AndroidDeepLinkPostProcessor : IPostGenerateGradleAndroidProject
    {
        public int callbackOrder => 99;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            string manifestPath = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            if (!File.Exists(manifestPath)) return;

            var doc = new XmlDocument();
            doc.Load(manifestPath);

            const string androidNs = "http://schemas.android.com/apk/res/android";
            var nsMgr = new XmlNamespaceManager(doc.NameTable);
            nsMgr.AddNamespace("android", androidNs);

            XmlNode activityNode = doc.SelectSingleNode("//application/activity[@android:name='com.unity3d.player.UnityPlayerActivity']", nsMgr)
                                ?? doc.SelectSingleNode("//application/activity[1]", nsMgr);
            if (activityNode == null) return;

            // Avoid duplicate injection
            if (activityNode.SelectSingleNode("intent-filter/data[@android:scheme='aegismech']", nsMgr) != null)
                return;

            XmlElement intentFilter = doc.CreateElement("intent-filter");

            XmlElement action = doc.CreateElement("action");
            action.SetAttribute("name", androidNs, "android.intent.action.VIEW");
            intentFilter.AppendChild(action);

            XmlElement catDefault = doc.CreateElement("category");
            catDefault.SetAttribute("name", androidNs, "android.intent.category.DEFAULT");
            intentFilter.AppendChild(catDefault);

            XmlElement catBrowsable = doc.CreateElement("category");
            catBrowsable.SetAttribute("name", androidNs, "android.intent.category.BROWSABLE");
            intentFilter.AppendChild(catBrowsable);

            XmlElement data = doc.CreateElement("data");
            data.SetAttribute("scheme", androidNs, "aegismech");
            data.SetAttribute("host", androidNs, "lichess-callback");
            intentFilter.AppendChild(data);

            activityNode.AppendChild(intentFilter);
            doc.Save(manifestPath);
        }
    }
}
#endif
