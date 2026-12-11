import unittest

from solvers.portfolio_solver import solve_portfolio


def site(number, x):
    return {
        "featureId": number,
        "parcelNumber": number,
        "district": "QA",
        "category": "utility",
        "healthScore": 100,
        "centroidX": x,
        "centroidY": 0,
    }


def cluster(number, x):
    return {"clusterId": number, "name": number, "centroidX": x, "centroidY": 0, "population": 410}


class ServiceCoverageTests(unittest.TestCase):
    def test_release_obeys_readiness_distance_and_district_capacity(self):
        parcels = [
            dict(site("A", 0), category="untransacted", healthScore=78, areaSqM=100, releaseValue=200),
            dict(site("B", 30), category="untransacted", healthScore=78, areaSqM=100, releaseValue=180),
            dict(site("C", 600), category="untransacted", healthScore=78, areaSqM=100, releaseValue=160),
            dict(site("D", 900), category="untransacted", healthScore=60, violationStatus=1, areaSqM=100, releaseValue=900),
            dict(site("E", 1200), category="transacted", healthScore=78, areaSqM=100, releaseValue=950),
        ]
        result = solve_portfolio({
            "parcels": parcels, "w_risk": 0, "w_release": 1, "w_service": 0,
            "district_max_release_area": {"QA": 200}, "anti_cannibalization_dist": 100,
        })
        released = [item["parcelNumber"] for item in result["assignments"] if item["action"] == "release"]
        self.assertEqual(["A", "C"], released)
        self.assertEqual(200, result["summary"]["totalReleasedAreaSqM"])

    def test_no_selections_without_coverage(self):
        result = solve_portfolio({"parcels": [site("A", 0), site("B", 50)]})
        self.assertEqual(0, result["summary"]["serviceCount"])

    def test_redundant_site_does_not_increase_covered_population(self):
        result = solve_portfolio({
            "parcels": [site("A", 0), site("B", 50)],
            "clusters": [cluster("C", 1)],
            "service_radius_m": 120,
        })
        self.assertEqual(410, result["summary"]["populationCovered"])
        self.assertEqual(1, result["summary"]["serviceCount"])
        selected = next(item for item in result["assignments"] if item["action"] == "service")
        self.assertIn("120 m", selected["whySelectedEn"])

    def test_unreachable_cluster_requires_an_explicit_relaxation(self):
        result = solve_portfolio({
            "parcels": [site("A", 0)],
            "clusters": [cluster("C", 1), cluster("D", 3000)],
            "min_service_coverage_ratio": 1,
        })
        self.assertEqual("OPTIMAL_WITH_RELAXATION", result["status"])
        self.assertIn("service_coverage_relaxed", result["relaxedConstraints"])
        self.assertEqual([True, False], [value["covered"] for value in result["coveredClusters"]])
