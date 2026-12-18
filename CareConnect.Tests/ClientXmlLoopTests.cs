using System.Xml.Linq;
using CareConnect.Services;

namespace CareConnect.Tests
{
    public class ClientXmlLoopTests
    {
        private static string Sample(string name)
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "TestMessages", "client-xml"))) d = d.Parent;
            Assert.NotNull(d);
            return File.ReadAllText(Path.Combine(d!.FullName, "TestMessages", "client-xml", name));
        }

        private static readonly string[] OrmRows =
        {
            "MessageHeader/SendingApplication", "MessageHeader/MessageControlId",
            "DemographicEntity/Patient/Person/MedicalRecordNumber",
            "DemographicEntity/Patient/Person/PersonName/LastName",
            "DemographicEntity/Patient/Person/PersonName/FirstName",
            "DemographicEntity/Patient/Person/DateOfBirth", "DemographicEntity/Patient/Person/Gender",
            "Order[n]/OrderId", "Order[n]/FillerOrderNumber", "Order[n]/OrderStatus", "Order[n]/OrderDateTime",
            "Order[n]/OrderedTest/TestCode", "Order[n]/OrderedTest/TestName"
        };

        [Fact]
        public void Client_orm_xml_with_two_requests_keeps_both_orders()
        {
            var sample = Sample("ORM_multi.xml");
            var rows = OrmRows.Select(p => new ClientPathAutoMapper.Row { PropmPath = p }).ToList();
            var map = ClientPathAutoMapper.Map(sample, rows);
            Assert.True(map.Ok);
            Assert.Contains("[n]", map.Paths["Order[n]/OrderId"]);

            var propm = XmlTemplateParser.RewriteClientXmlToProPM(XDocument.Parse(sample), map.Paths);
            var orders = propm.Root!.Elements("Order").ToList();
            Assert.Equal(2, orders.Count);
            Assert.Equal("ORD-500", orders[0].Element("OrderId")?.Value);
            Assert.Equal("ORD-501", orders[1].Element("OrderId")?.Value);
            Assert.Equal("93000", orders[1].Element("OrderedTest")?.Element("TestCode")?.Value);
        }

        [Fact]
        public void Client_oml_xml_with_two_requisitions_and_samples_keeps_both()
        {
            var rows = new[]
            {
                "MessageHeader/SendingApplication", "MessageHeader/MessageControlId",
                "DemographicEntity/Patient/Person/MedicalRecordNumber",
                "DemographicEntity/Patient/Person/PersonName/LastName",
                "DemographicEntity/Patient/Person/PersonName/FirstName",
                "Order[n]/OrderId", "Order[n]/Priority", "Order[n]/OrderDateTime",
                "Order[n]/OrderedTest/TestCode", "Order[n]/OrderedTest/TestName", "Order[n]/ClinicalInfo",
                "Specimen[n]/SpecimenId", "Specimen[n]/SpecimenType", "Specimen[n]/CollectionDateTime"
            }.Select(p => new ClientPathAutoMapper.Row { PropmPath = p }).ToList();
            var sample = Sample("OML_multi.xml");
            var map = ClientPathAutoMapper.Map(sample, rows);
            Assert.True(map.Ok);
            var propm = XmlTemplateParser.RewriteClientXmlToProPM(XDocument.Parse(sample), map.Paths);
            var orders = propm.Root!.Elements("Order").ToList();
            var specs = propm.Root.Elements("Specimen").ToList();
            Assert.Equal(2, orders.Count);
            Assert.Equal("LAB-10", orders[1].Element("OrderId")?.Value);
            Assert.Equal("80053", orders[1].Element("OrderedTest")?.Element("TestCode")?.Value);
            Assert.Equal(2, specs.Count);
            Assert.Equal("SP-2", specs[1].Element("SpecimenId")?.Value);
        }

        [Fact]
        public void Propm_oru_xml_keeps_which_order_each_result_belongs_to_and_the_comment()
        {
            const string xml = @"<Mainroot><MessageHeader><MessageType><Message>ORU</Message><SubMessage>R01</SubMessage></MessageType></MessageHeader>
  <Order><PlacerOrderNumber>A1</PlacerOrderNumber></Order><Order><PlacerOrderNumber>A2</PlacerOrderNumber></Order>
  <Observations>
    <Observation><OrderNumber>A1</OrderNumber><ObservationIdentifier>1</ObservationIdentifier><ObservationValue>5</ObservationValue></Observation>
    <Observation><OrderNumber>A2</OrderNumber><ObservationIdentifier>2</ObservationIdentifier><ObservationValue>6</ObservationValue><Comment>high</Comment></Observation>
  </Observations></Mainroot>";
            var rows = new[] { "Observations/Observation[n]/ObservationIdentifier", "Observations/Observation[n]/ObservationValue" }
                .ToDictionary(p => p, p => p);
            var propm = XmlTemplateParser.RewriteClientXmlToProPM(XDocument.Parse(xml), rows);
            var obs = propm.Root!.Element("Observations")!.Elements("Observation").ToList();
            Assert.Equal(2, obs.Count);
            Assert.Equal("A1", obs[0].Element("OrderNumber")?.Value);
            Assert.Equal("A2", obs[1].Element("OrderNumber")?.Value);
            Assert.Equal("high", obs[1].Element("Comment")?.Value);
        }

        [Fact]
        public void Propm_xml_keeps_demographic_fields_that_have_no_mapping_row()
        {
            const string xml = @"<Mainroot><DemographicEntity><Patient><Person><MedicalRecordNumber>M1</MedicalRecordNumber>
  <PersonName><LastName>Fam</LastName><FirstName>Giv</FirstName><suffix>Jr</suffix><Prefix>Mr</Prefix></PersonName>
  <PersonPhoneNumber><Number>111</Number></PersonPhoneNumber><PersonPhoneNumber><Number>222</Number></PersonPhoneNumber>
  </Person></Patient></DemographicEntity></Mainroot>";
            var rows = new[] { "DemographicEntity/Patient/Person/MedicalRecordNumber", "DemographicEntity/Patient/Person/PersonName/LastName",
                               "DemographicEntity/Patient/Person/PersonPhoneNumber[1]/Number" }.ToDictionary(p => p, p => p);
            var propm = XmlTemplateParser.RewriteClientXmlToProPM(XDocument.Parse(xml), rows);
            var person = propm.Root!.Element("DemographicEntity")!.Element("Patient")!.Element("Person")!;
            Assert.Equal("Jr", person.Element("PersonName")?.Element("suffix")?.Value);
            Assert.Equal("Mr", person.Element("PersonName")?.Element("Prefix")?.Value);
            Assert.Equal(2, person.Elements("PersonPhoneNumber").Count());
        }
    }
}
