using System;
using System.Security.Cryptography.X509Certificates;

namespace Mtf.Network.UnitTest.TestHelpers
{
    /// <summary>
    /// Self-signed certificates (RSA 2048, CN=..., SAN localhost and 127.0.0.1, valid for 50 years) made for the TLS tests.
    /// They were made with CertificateRequest, which .NET Framework 4.6.2 does not have.
    /// </summary>
    internal static class TestCertificates
    {
        private const string Password = "test";

        private const string ServerPfx =
            "MIIKKAIBAzCCCdQGCSqGSIb3DQEHAaCCCcUEggnBMIIJvTCCBdMGCSqGSIb3DQEHAaCCBcQEggXAMIIFvDCCBbgGCyqGSIb3DQEMCgECoIIFMTCCBS0wVwYJ" +
            "KoZIhvcNAQUNMEowKQYJKoZIhvcNAQUMMBwECFUXNT2tgsN6AgIH0DAMBggqhkiG9w0CCQUAMB0GCWCGSAFlAwQBKgQQRq8Y0HSWC/vEWRL8QSxy/ASCBNAD" +
            "3H2FXcQKMB9UcfXSingfPtW7KVbVHojyPvt7Kp/E3f5RSvwdMpmVuVOcuAPzqiXdo0eTm9LDZQPPwIwHXr3VZXN8uw6qG6F9ZaLSGV7LeCOMDfIQ5WMDKbQR" +
            "MjRqU4Y55UWanEgpiDYg99gtKjJPZGSa2WDPC+c6hDeQcaInjZpooGlHy69D/0PDmDpsKG+slwVYcXyJwPHTNa6ae06HK41vI0vytE3BR55EMNMUgY27B7zw" +
            "hNV21DPeSOolzx35sVHU1/C7qeBdFt5vqNBydz+TYE/dmEQuYOnQK+WxAaLsfD9QtjX5aWoeDRr136ocFNPM8RMiKdpcorb3YQODRCI5Uj2TmNXZfy7qvaoz" +
            "gxFOyf16vSAue+JUBSoyzjEaLQWNKDPkw7tpMJ/VFsh6hyzWUvTgymwxo8ChnqD5xjLiBk4srD8ij2rGum/726T8fVm1G3PHPChPuYtazaYb/ITOs9yLVXg0" +
            "Enzo2nDKZjsLesD5mgZ6+PlcSTtS0eB66fMvwBL60ZeKl5vjiCrkngGarO3NlzAvhZLxh+jO46Dpt5ALylXZ5HMPj/Coo2hmvL4LPV1QheGTnx4zbaQy6TV5" +
            "KQqNl9MC0GdcKIscGmKJt/nA5Mnz1Fb4VLyRR2CSzpwB68L8FYeoLVjpuLInFwU8ww6RKT4JyEwJeRQ2eiy2T1fEG6Uo+zqYzDv5W2uLKbYGA5KLBFxgWzzc" +
            "8YijeA6U23R10YsFEUtaoCTMlmwOCLm8My6xw+121DRYB2PoQQtjwZCjPbrae52TG3lI1+FULUqGXHFD4B6j6jnKo0iMWvSVi9jh+ZSRfoQZi+QFwXvV6B9g" +
            "OBYVa10/hy7BN4Ksm77oYBPlz8igHQy968Bt1y3hcB6a1b4LhH0o/0KjTenCSy2WDEYLvdgIZyFXxKpKre8huPD9LksL82iwg2ubCVE6iJ1qpSrj8VKu4PK+" +
            "OHgcOjuaZgpLIfNH3b/DAEArQaJgYFFZEybb0u5C7QVNNgEJGBIdOb/pVZpzX6d/VAtF5FTf4C51eJOG9W6Rnw1+KJRVBwje2HhT7VHBnCzWPkmNijzjuY54" +
            "yytpXhweVfRLwZ9Cf98cy3v7dsPJnmGh8ZuqHyObj7FbTfEkdJBBGq9JAHSPqPW0pOaVzYIgahpC61PFFPKKS2SZQweNLODkDL1x7XG/EmLEnfNRhgs/Vr/t" +
            "SKOkpun50P27q7gkxJvLoqbgjHSfhIIu66thGa6G6cJfo1z6XopdCMYzN10Gw3yBUc+3645NhCxWBGRQjTKSSLUurF3+tT+DPm8AUYTL5/hcx6slC5fnU/ot" +
            "RbfKkKtp+CyMh00MwiQ3x7jEBFf1nQ3nlnmRBun58g6XAAKQV2pfFwJyG5xQpfZFz335ne5O30mSJ6IwDi7rLjlKFNqNmcoLWG+upK5x4MsKNwcQRVrOqp1E" +
            "n4ipT+Tf+bqtW1/63R1uYi8btKjFvyk1DUcGdjysZ+8dLJirT1DSib328bMQHJ153VI+U+yL6f0ttG3SKTJlEgOu5eYh5tJMNJdVXTCEt+yeIHEaplWPPRcQ" +
            "QaG+qDoDt820l4KC8z2L1r6/E3jIEo3f7Nehox2foQqjBcHRwIrzoRT9qpKrZCAcP6sLGY6kkQucE5342TF0MBMGCSqGSIb3DQEJFTEGBAQBAAAAMF0GCSsG" +
            "AQQBgjcRATFQHk4ATQBpAGMAcgBvAHMAbwBmAHQAIABTAG8AZgB0AHcAYQByAGUAIABLAGUAeQAgAFMAdABvAHIAYQBnAGUAIABQAHIAbwB2AGkAZABlAHIw" +
            "ggPiBgkqhkiG9w0BBwagggPTMIIDzwIBADCCA8gGCSqGSIb3DQEHATBXBgkqhkiG9w0BBQ0wSjApBgkqhkiG9w0BBQwwHAQIAgiC3sJkVBkCAgfQMAwGCCqG" +
            "SIb3DQIJBQAwHQYJYIZIAWUDBAEqBBDkfoV9cQBmenb4qTTeBucqgIIDYH0JzVG+vmjbW7A7OX0Pwh7b3DYReJ4an+666B7ZpQDXFMJnbCp3n5jVbSWSX/PL" +
            "UZSnH2alAf2vlDcHJ5TqLOdo2plsYcgrnf3E6niHByGdq6HEaOzCvqJZowFlpjiG6lWwHac31SNEeKUgD3oy2+xp49yKtgmvbqyu5X2s2ci67WpvcunlAI1U" +
            "taBS19WZ32XJVuMha2h6btSaiWUm8fCIdm06KIxUqD43rshICatNbGh6oVNdtZsr1J5OgRT/f++FiTJXL1yAVJOI54W1NkrQzcO+V+MwrAsMPxMntubma1do" +
            "Mxpxr4Fx68xfhNVLIMEXTryLQo6j7XhC5Ah58FFyT2/hNkBSXrzbkvaG2GE3ANZV9AdM3+fR6R8epuf9mL3+bT6PDGf5hOFuCcItqh/CvO0UIcdY5+HVMLM3" +
            "ghirikR5mbQ6sJRCaZMC1vpAG+nE0bNQ7F3McWoo3svm2oUxLLQpnJNB6X26NWYwtF+q2n5CZUe7RB364aMxO6UHGPEDkpFzLjHan2ttWgqdBBRDOBdtSTjC" +
            "kILcu32mj47gEr3GLC3wZG0LJH1NkyiKx2LYzoutZBxc87z73MP0OzIxddhxfnb7S6jXXPOdO7OR14mdO9PLMA9wD+14SnDZrBKJQg/Di9GsIcfsO5yICrRM" +
            "6zSfgPJGmy1RQZ/udc2EcVIzWu6s3gI+AmineVqMlU/8FtB32xNzFE+3F3olvYzH0qL8mTF4l75qwSmLhnSAyqa8Sf5punAsL8/q8qcpOrhVIuRw0yKk6dC6" +
            "5drjRqlCmv2fYlaHExhul/AaTGMn+g/6F4nzUFjqwVCVNzVhnmu2oKhZEZKZfWlA/2DVdxoJQ3yv6YQ9mvj6/AJr6XSLahFwRlLy5NvsURRZ+6LYi2xzdS2B" +
            "oQBI5mcQwZDZgUQQ2rkJYohjVkHH18a8bTMPIoUygzp/pVQ6o6e8J4geF8E2Zxlwm1WRqPLuk1LXUvqzKUQTiu/RjmFslD37pyQEz10KUGHx01jlNk0JG72U" +
            "tdJ1ucJgQWGzV8gLzUONCeyEAK4as28o+nLTd0HrT40QnMhe/eVAj0fbVV7qBQHYqolzN68GKgfyHCxxhb3TJSXm+UKucCRXz0bhKm6oT8DCWVK+LqcsYck0" +
            "7/8l71frRDBLMC8wCwYJYIZIAWUDBAIBBCDaqyE4SpCz/Jk2SeNB2MBuVaigG6ncvvztNdZLxpduCQQUsiizfK8emzo+hIpFDI6NlExAqo0CAgfQ";

        private const string OtherServerPfx =
            "MIIKKAIBAzCCCdQGCSqGSIb3DQEHAaCCCcUEggnBMIIJvTCCBdMGCSqGSIb3DQEHAaCCBcQEggXAMIIFvDCCBbgGCyqGSIb3DQEMCgECoIIFMTCCBS0wVwYJ" +
            "KoZIhvcNAQUNMEowKQYJKoZIhvcNAQUMMBwECAZaeCfodNRNAgIH0DAMBggqhkiG9w0CCQUAMB0GCWCGSAFlAwQBKgQQKPyvwObP8yXcZsGIX50jeASCBNB+" +
            "d1W4J5yowehBL6tgHKsaFbG+d0dDd9NltwcdXSs26SIINiIX9CQJIpCGFBW9HBtCR4jT8W/GzV3upYQRkROH+8byZVlQpe7wA97qiUKjamaL4tn9pi8TPZpU" +
            "1YfHVKLJdgLdBxWq+2lyraShL2a1Wvj5wCfja4lsvXaB2RbiOdwEreTia70qDwymQquUK2dXvlcWdqd5Ks7HK4erBIXQpMOrbrJCY1asq/O4NiqaxTqNgeRn" +
            "yL2rc3cQwfUUT/aGK7kWQRkRDFzV4jHBfBQ3fVCqj5qP4+jECQCXhVwPN2tYiCGtNw31p7SxvMFmR69SX76NT+Ghh4DCJ4j1cjhbJBr3HXV5j6zH1FkAifRd" +
            "/j/dkhoghRogLKhrOY5s4E08iDHBe/znR10mkYXFvmFtkAJqj6y2mw2IXYX9F/uxJSYlbL7dtU7JpWXbO+d9c3sdqeahrumwTCP4xCSZh+1pR7fLlKth1WDD" +
            "myVcf29AdAEJYLrMPOzJ/P9uJjuQbluzPljq7aXjQJzEwfoFU7UsD3b2FPH8N1YIVMZpGGS+GFNEWmajz3wxjirjKdfbnkWU3tBJkFsV8CiXDk7Xx+/dKr6E" +
            "iIDK7Z3RF7CSQvfoKWNjj7caXl8ZLB8mgZ5TwNoVNk7cKikfYM5QHHZq27nPWP34j5WmjNVZCPvjX3CRi3cnqYUrsYiOqG8vXwC4HagyV+DkpjmE/Q5actbJ" +
            "gGKkpSXs/iMjJYFOtDXpu0JLcgKosn0DN46B+ILqHRhIDyWfoKIbVWUfkahTzrSJUKBPQGvjtoaoRzGZR5P/TMUXCWeUc+/jgUD+qhw37TkORW9EIgoCBvOu" +
            "sbPzexYAVzt9fi/p+PFGoJdMr9tMjgS8+fdoh7XVlzovByVijyRflyPpfYrdZg76bhUIihpi48S22tviK6rybbjq3vGTQrb67Qccs4LwvgoRatC2JAoxjOI5" +
            "7gNCBDPM2aLT5kfYpBUAURrQmcHz+bc8yX5C4JpthJqOkUSxqLnh7oYuYDPrPM34J31MorhpdHFAgYpVg9d0DexfI/CLLR4rpSqrrcJjVwWjgK/MvhU6aXHS" +
            "S2Z7MWRbISrdvzo7MkjVjY6NDwGvgOgbJ0sXe3XrwfarGfpzLuYzwOaXVVPgIqpq08Lk+/OZawX6mhzYxqadLmaWY4tP/k/2ymjcaRSA0iue32YYz0LlCWfk" +
            "Llzm+bGA6Ri4rlk65FHpudQydNOjlc9piko9PNnXc1D90xNQBet2763e1198wgVUGBdmQ+F9TFAqG56IGbVJBg7yat3E3BQB21gTLJW7ON96jqYASGK2OYec" +
            "MaCbuUmlKnZAp5T8wpBjbVtt8reITfZN5HfGUqllYcMZUm/BwYKZxAelD0Yp+Ilyz35qLQJlJlDJo3nja0kuVHj9N5dGcK26gprHdn6NbgoSsocKpLPC+7NZ" +
            "wFwfCrvGHWo994L89liOvxD7+k8GovPTT3u25haxzQiGFyd/XjY8WHepuV1FGeFv7D58ngSWb0ZDLFtZSNxobxKGY00rkLJncVLeP6kWNxwcm6Xs/iXnSYXy" +
            "ikiA+TsEKZVPHGowNqgbpH2LG8RqLL9rPg66177myo15zLR7FxJqzVWX5BRo48RSMxaILkLeT+byB6gYGDF0MBMGCSqGSIb3DQEJFTEGBAQBAAAAMF0GCSsG" +
            "AQQBgjcRATFQHk4ATQBpAGMAcgBvAHMAbwBmAHQAIABTAG8AZgB0AHcAYQByAGUAIABLAGUAeQAgAFMAdABvAHIAYQBnAGUAIABQAHIAbwB2AGkAZABlAHIw" +
            "ggPiBgkqhkiG9w0BBwagggPTMIIDzwIBADCCA8gGCSqGSIb3DQEHATBXBgkqhkiG9w0BBQ0wSjApBgkqhkiG9w0BBQwwHAQIrm8OMfn1LTkCAgfQMAwGCCqG" +
            "SIb3DQIJBQAwHQYJYIZIAWUDBAEqBBAIFIngjODAzvUtnIAsRgE8gIIDYDtcrp6de8E/WK5j5lH6o+LwrHI0He4Z1t4Q8zSkAnX0hGFZSyI+ftLUdhrB5XMB" +
            "V7GCgVfPAF6UEp0Gnqv5fqk3lZprJ0Jo2gkvCtb0ct9VwINUPDZwHUfQvGK4Ovzu7JqE3jmXGlV154M8y0erTKd1Zd1LQHIbtK/7G6ZeoZ/kLWk1OtB+hka1" +
            "TWlgx+16vrrZtEQJ1t/THwNSalaFzLXU8Wl7XSZH/58LmodfINgulBq5KMQU49j3uRL/0oDi6IWAk9OPooueO36ot/OUtVsOgaubxUAK9tIbwM0GxtEQeakZ" +
            "uHAhS/uvZtQMv2rxma/BsVZC0cuRlJ3nKt/kkOkZcdQKepmg36E0JFiUEhlF1SkGOsEp73/cJA0rInw7q4m+s2lYiIYqyDq2hmg2N/vKriC3NAauQQPCmg2S" +
            "Eg1ZUwVNs+RG32UVmX15xilI2D6l2mXCMvV4ASMxq8A5IWaTx/YltWNvwuF99qYQWcEjn7scT2ZNqioxF2sxkI1t2f44RkrO5lh5dP9OeHo4q1Krs/xDwXQE" +
            "V/I71L2gf+I3/Iu+d7EVR4rUbDaSRm46gI08ltefyjdEYn5qHbDFxBIVJetTuaHZC7uE32EnuV+0mqCIHUvNzdl8RI6fBtl8Np7ptytj7r39Svpkpu0GGglP" +
            "XKi15j1gRT6WN1kw9kx3DiZXpk96dtvOdxozDeUrabFDScekYsDsxmYMiIXGAOoFjTgNLKL8R3QS1GEJ7n81LKD5LmcIXJaMwT+Wka1fzgkP3j6ppbjVjSUH" +
            "nuVnJRwrNdLet1qEYoWS4vF5W4ZxElPjU8SXTWR4WPZ0ze9Xb1IYhdIldTszc3HFal/f+dHyZOlFNSXpfEe95D/cbvrO5SBhSzcbgXSIiKXuFu0PHcWwQCmL" +
            "2wS294bW+Dbql1vTbq42NzEIyiQf/T9Rn4UJiBchjk6qZ4jTd75ukXgU17kclQvG6IjrucatlFO0duC5SCm2x89qn+MmKHkaBl4r9NT7zl6iaX3xnVRbZ3Wo" +
            "Hh+2GDWNrrNTtUrtNAdZocv8VmnfrN0w1X87P87NTAV2LnF4RTCpqlk2g8gTblT/C1koit88VSgNB7h+bgn+VtP9deRYk2c02wKyppGbIky5ZsoRxrL0pFaN" +
            "3IGkwBvsKjBLMC8wCwYJYIZIAWUDBAIBBCCx3VMlSOCGv+yekHBFaZgKRlB61kk9mCCRyNzCno3AMgQUYm7c1s2eN4dmv7NQdFGNke+0qqYCAgfQ";

        public static X509Certificate2 Server() => Load(ServerPfx);

        public static X509Certificate2 OtherServer() => Load(OtherServerPfx);

        private static X509Certificate2 Load(string pfx)
        {
            var bytes = Convert.FromBase64String(pfx);
#if NETFRAMEWORK
            return new X509Certificate2(bytes, Password);
#else
            return X509CertificateLoader.LoadPkcs12(bytes, Password);
#endif
        }
    }
}
