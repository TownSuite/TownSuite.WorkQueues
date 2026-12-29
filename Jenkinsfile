
library 'ts-jenkins-shared-library@main'

// main and release branches start at most one build an hour instead of one per push: a push
// that arrives inside the hour waits in the queue, later pushes fold into that one build, and
// it builds the newest commit when the hour is up. A build started by hand is not held back
// (userBoost). Pull requests and other branches build on every push; the limit there is set
// too high to ever apply. TownSuite/TownSuite.IssueTracker#17881.
int builds_per_hour = townsuite.is_publishing_branch() ? 1 : 1000

// The build's time limit comes from the shared library, so that it changes in one place for every
// repository. TownSuite/TownSuite.IssueTracker#16449.
int job_timeout = townsuite.job_timeout_minutes()

pipeline {
    agent none
    options {
        rateLimitBuilds(throttle: [count: builds_per_hour, durationName: 'hour', userBoost: true])
        copyArtifactPermission('*/TownSuite-Artifact-Publish')
        buildDiscarder(logRotator(numToKeepStr: '10'))
        timestamps()
        timeout(time: job_timeout, unit: 'MINUTES')
    }
    environment {
        AUTOCONFIGURE_NUGET = 'true'
        AUTOCONFIGURE_DOCKER = 'true'
    }
    stages {
        stage('Start Automation Script') {
            agent { label 'starting-agent' }
            steps {
                script {
                    townsuite_automation2.start_linux()
                }
            }
        }
        // The build runs beside the AI code review rather than after it, so the review adds no time
        // to the build and holds no build VM. The build stage is not re-indented under this block.
        stage('Build and Review') {
            parallel {
        stage('Pipeline') {
            agent { label townsuite_automation2.get_linux_label() }
            stages {
                stage('Environment Setup') {
                    steps {
                        script {
                            townsuite.common_environment_configuration()
                            townsuite.checkout_scm()
                        }
                    }
                }
                stage('Build') {
                    steps {
                        sh 'dotnet build TownSuite.WorkQueues.sln --configuration Release'
                    }
                }
                stage('Test') {
                    steps {
                        sh '''
                        dotnet test TownSuite.WorkQueues.Testing/TownSuite.WorkQueues.Testing.csproj \
                            --configuration Release \
                            --no-build \
                            --logger "nunit"
                        dotnet test TownSuite.WorkQueues.Server.Testing/TownSuite.WorkQueues.Server.Testing.csproj \
                            --configuration Release \
                            --no-build \
                            --logger "nunit"
                        dotnet test TownSuite.WorkQueues.Dashboard.Testing/TownSuite.WorkQueues.Dashboard.Testing.csproj \
                            --configuration Release \
                            --no-build \
                            --logger "nunit"
                        '''
                    }
                    post {
                        always {
                            nunit testResultsPattern: '**/TestResults/*.xml'
                        }
                    }
                }
                stage('Performance') {
                    options {
                        timeout(time: 20, unit: 'MINUTES')
                    }
                    steps {
                        // Fails the build when a scenario falls outside
                        // TownSuite.WorkQueues.Server.LoadTest/baseline.json.
                        sh "${env.WORKSPACE}/run_loadtest.sh"
                    }
                    post {
                        always {
                            script {
                                if (fileExists('build/loadtest/report.json')) {
                                    townsuite.archiveWithRetryAndLock('build/loadtest/report.json', 3)
                                }
                            }
                        }
                    }
                }
                stage('Code Sign') {
                    when {
                        expression { return env.BRANCH_NAME.startsWith('PR-') == false }
                    }
                    steps {
                        echo 'Code Signing happening here....'
                        script {
                            townsuite.codesign "${env.WORKSPACE}", "*TownSuite*.dll;*TownSuite*.exe", false
                        }
                    }
                }
                stage('NuGet Pack') {
                    steps {
                        // The publish job names the release and the tag from this file, so write it from
                        // the version and the commit that were just built, not from a copy in the repository.
                        sh '''
                        mkdir -p build
                        VERSION=$(grep -m1 "<Version>" Directory.Build.props | sed 's/[^0-9.]*//g')
                        if [ -z "$VERSION" ]; then
                            echo "Could not read Version from Directory.Build.props"
                            exit 1
                        fi
                        echo "VERSION=$VERSION" > build/parameterproperties.txt
                        echo "GITHASH=$(git rev-parse --short HEAD)" >> build/parameterproperties.txt
                        echo "GITHASH_FULL=$(git rev-parse HEAD)" >> build/parameterproperties.txt
                        cat build/parameterproperties.txt
                        '''
                        sh '''
                        dotnet pack TownSuite.WorkQueues/TownSuite.WorkQueues.csproj \
                            --configuration Release --no-build --output build
                        dotnet pack TownSuite.WorkQueues.Postgres/TownSuite.WorkQueues.Postgres.csproj \
                            --configuration Release --no-build --output build
                        dotnet pack TownSuite.WorkQueues.SqlServer/TownSuite.WorkQueues.SqlServer.csproj \
                            --configuration Release --no-build --output build
                        dotnet pack TownSuite.WorkQueues.Redis/TownSuite.WorkQueues.Redis.csproj \
                            --configuration Release --no-build --output build
                        dotnet pack TownSuite.WorkQueues.Sqlite/TownSuite.WorkQueues.Sqlite.csproj \
                            --configuration Release --no-build --output build
                        dotnet pack TownSuite.WorkQueues.HealthChecks/TownSuite.WorkQueues.HealthChecks.csproj \
                            --configuration Release --no-build --output build
                        dotnet pack TownSuite.WorkQueues.Client/TownSuite.WorkQueues.Client.csproj \
                            --configuration Release --no-build --output build
                        dotnet pack TownSuite.WorkQueues.Dashboard/TownSuite.WorkQueues.Dashboard.csproj \
                            --configuration Release --no-build --output build
                        dotnet pack TownSuite.WorkQueues.OpenTelemetry/TownSuite.WorkQueues.OpenTelemetry.csproj \
                            --configuration Release --no-build --output build
                        '''
                    }
                }
                stage('Build - Linux Docker Image') {
                    steps {
                        sh "${env.WORKSPACE}/buildrelease_dockerimages.sh"
                        script {
                            if (!env.BRANCH_NAME.startsWith('PR-')) {
                                townsuite.archiveWithRetryAndLock('build/oci/*.tar', 3)
                            } else {
                                echo 'PR build detected, skipping Docker image archiving'
                            }
                        }
                    }
                }
                stage('Code Sign Detached') {
                    when {
                        expression { return env.BRANCH_NAME.startsWith('PR-') == false }
                    }
                    steps {
                        echo 'Code Signing happening here....'
                        script {
                            townsuite.codesign "${env.WORKSPACE}/build", "*.nupkg", true
                        }
                    }
                }
                stage('Archive') {
                    steps {
                        echo 'archiving artifacts'
                        script {
                            townsuite.archiveWithRetryAndLock('build/*.SHA256SUMS,build/*.sig,build/*.nupkg,build/parameterproperties.txt', 3)
                        }
                    }
                }
            }
        }
                stage('AI Code Review') {
                    when {
                        // Pull request builds only: the review needs a pull request to read and comment on.
                        // Renovate PRs are version bumps; there is nothing for the reviewer to assess.
                        expression { return env.BRANCH_NAME.startsWith('PR-') && !(env.CHANGE_BRANCH ?: '').startsWith('renovate/') }
                    }
                    // On an LXC agent of its own, which townsuite.ai_code_review() starts and stops. No agent
                    // here: the helper places itself. It keeps the review advisory (unstable, never failed).
                    steps {
                        script {
                            townsuite.ai_code_review()
                        }
                    }
                }
            }
        }
    }
    post {
        always {
            CleanupVirtualMachines()
        }
        success {
            echo 'Pipeline executed successfully.'
        }
        failure {
            echo 'Pipeline failed.'
        }
        aborted {
            echo 'Pipeline was aborted.'
        }
    }
}

def CleanupVirtualMachines() {
    node('stopping-agent') {
        cleanWs()
        script {
            townsuite_automation2.stop_automation()
        }
    }
}
