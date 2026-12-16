using System;
using System.IO;

namespace QingJian
{
    // A reserved 0.0.0.0 record containing dummy digests. No private key or network is needed.
    internal static class FeedSignatureTests
    {
        const string Vector="iAy5rQU8FKr1PzdIxpZkqPGmpMIBYNuN870l1VTb3aKcxeVjo64KJTVasnOqXQCpQrmRGv4e2XHY3QWEUzW4wJJzoyvkuGoN7q5VEwAQKn9iReDIc9sS5b66MABSaWMXKQDln4q5JRrw9avsxz6xd+Jm8mEXHko7y+7wN19GV9mpnyoDYQrU4vsXfegN6unHRBlupPHwBChTMZT9jRRHrBLS4V0sNJi5HVioYqavVup3KT6r5SYvMgERiceyfq+aQLQUgXeTYsbhi5hziK8KtMMia9VRlomK9c9DMaLufEAFRIRjpgyJk0D5x4Wi+Y2xgNbP19qHRHsrf/wR5pSjv0PTv6HZNR3dJ9+MBYWVa/eiM005p0bFiNFheeGGDRCRaXPOcFFRZYmqlKXZq2VX/Jw3s55OR2+hHGsM2UoZTgO8WyWFqEXrjAoLLyf/IV6Asoj/7FK5rZOFaZySY/SYIEWIOjHHephc6IexgYqmRvwxPmcAc6fFk8rfVIlIpbwo";
        static int count;
        static void Reject(string[] input)
        {
            try{FeedSignature.Verify(input);}
            catch(IOException){count++;return;}
            throw new Exception("An invalid update manifest passed verification.");
        }
        static void Test(string[] lines)
        {
            FeedSignature.Verify(lines);count++;
            for(int i=0;i<5;i++)
            {
                var changed=(string[])lines.Clone();
                changed[i]=i==0?"99999.1.2.3":(changed[i][0]=='A'?"B":"A")+changed[i].Substring(1);
                Reject(changed);
                changed[i]=null;Reject(changed);
                changed[i]=" "+lines[i];Reject(changed);
                changed[i]=lines[i]+"\n";Reject(changed);
            }
        }
        public static int Main(string[] args)
        {
            try
            {
                var record=new[]{"0.0.0.0",new string('0',64),new string('1',64),new string('2',64),Vector};
                Test(record);
                Reject(null);
                Reject(new[]{record[0]});
                Reject(new[]{record[0],record[1],record[2]});
                Reject(new[]{record[0],record[1],record[2],record[3],record[4],record[4]});
                Reject(new[]{"0.0.0",record[1],record[2],record[3],record[4]});
                if(args.Length==1)Test(File.ReadAllLines(args[0]));
                Console.WriteLine("Signed update feed passed "+count+" checks.");
                return 0;
            }
            catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
