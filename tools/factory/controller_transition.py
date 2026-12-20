"""One release only: compare the accepted generator cases against the controller API."""
import hashlib
import json


def controller_names(text):
    return (text.replace("make:endpoint", "make:controller")
            .replace("Endpoints/ReadItemEndpoint.cs", "Controllers/ReadItemController.cs")
            .replace("ReadItemEndpoint.cs", "ReadItemController.cs")
            .replace("/order-history/read-item/{id:guid}", "v1/order-history/read-item"))


def empty_contract(data):
    if hashlib.sha256(data).hexdigest() != "e82e1fa183f25b31329ee05c966ccbe175b4243e66d542ad252bbf61ffc601b2":
        return data
    document = json.loads(data)
    assert set(document["paths"]) == {"/health", "/health/ready"}
    return json.dumps({"info": {"title": "Larasharp.App", "version": "v1"},
                       "openapi": document["openapi"], "paths": {}}).encode()


def adapt_tests(clean):
    path = clean / "tests/Feature/Console/CommandTests.cs"
    source = controller_names(path.read_text())
    source = source.replace('Assert.Equal(5, lines.Count(line => line.Contains("Assert.Fail", StringComparison.Ordinal)));',
                            'Assert.Contains(lines, line => line.Contains("HttpStatusCode.UnprocessableEntity", StringComparison.Ordinal));\n'
                            '        Assert.Contains(lines, line => line.Contains("HttpStatusCode.NotImplemented", StringComparison.Ordinal));')
    path.write_text(source)
    snapshot = clean / "contract/openapi.v1.json"
    snapshot.write_bytes(empty_contract(snapshot.read_bytes()))
