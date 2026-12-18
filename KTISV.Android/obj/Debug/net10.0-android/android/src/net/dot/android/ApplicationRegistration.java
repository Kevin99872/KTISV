package net.dot.android;

public class ApplicationRegistration {

	public static android.content.Context Context;

	public static void registerApplications ()
	{
		// Application and Instrumentation ACWs must be registered first.
		mono.android.Runtime.register ("KTISV.Android.KtisvApplication, KTISV, Version=0.1.0.0, Culture=neutral, PublicKeyToken=null", crc64fbce269ff191e491.KtisvApplication.class, crc64fbce269ff191e491.KtisvApplication.__md_methods);
		mono.android.Runtime.register ("Avalonia.Android.AvaloniaAndroidApplication`1, Avalonia.Android, Version=12.0.2.0, Culture=neutral, PublicKeyToken=c8d484a7012f9a8b", crc6431345fe65afe8d98.AvaloniaAndroidApplication_1.class, crc6431345fe65afe8d98.AvaloniaAndroidApplication_1.__md_methods);
		
	}
}
