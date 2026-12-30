// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.
namespace TimePlanning.Pn.Infrastructure.Data.Seed.Data;

using System.Collections.Generic;

public class TimePlanningSeedEforms
{
    public static List<KeyValuePair<string, List<string>>> GetForms()
    {
        List<KeyValuePair<string, List<string>>> theList = new List<KeyValuePair<string, List<string>>>();
        List<string> headers = new List<string>
        {
            "00. Arbejdstid","00.01 Arbejdstid"
        };
        KeyValuePair<string, List<string>> item = new KeyValuePair<string, List<string>>("00. Arbejdstid", headers);
        theList.Add(item);

        headers = new List<string>
        {
            "01. Info eForm","01.01 Info eForm"
        };
        item = new KeyValuePair<string, List<string>>("01. Info eForm", headers);
        theList.Add(item);

        return theList;
    }
}